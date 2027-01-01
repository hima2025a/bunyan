using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>P1.6: مسارات كاملة عبر الخدمات، ومصفوفة الصلاحيات، وألا تظهر كلمة المرور في القاعدة أو السجل.</summary>
public sealed class IntegrationSecurityTests
{
    private const string AdminPassword = "Flow-Admin-2027";

    private static SetupRequest SetupRequest() =>
        new("شركة التكامل", "EG", "EGP", "flowadmin", "مدير التكامل", AdminPassword, AdminPassword);

    [Fact]
    public async Task Full_flow_setup_login_post_cancel_is_audited_in_order()
    {
        await using var t = await TestDb.CreateBareAsync();

        Guid companyId;
        await using (var db = t.NewContext())
            companyId = (await TestDb.Setup(db).CompleteAsync(SetupRequest())).CompanyId;

        await using var sessionDb = t.NewContext();
        var session = new UserSession();
        var auth = TestDb.Auth(sessionDb, session);
        var signedIn = await auth.SignInAsync(new SignInRequest("flowadmin", AdminPassword));
        Assert.True(signedIn.Success);

        var cash = await sessionDb.Accounts.SingleAsync(a => a.CompanyId == companyId && a.Code == "1110");
        var revenue = await sessionDb.Accounts.SingleAsync(a => a.CompanyId == companyId && a.Code == "4100");
        var year = DateTime.UtcNow.Year;

        var request = new PostingRequest(companyId, "REC", new DateOnly(year, 1, 15), Guid.CreateVersion7(), null,
        [
            new JournalLine { AccountId = cash.Id, Debit = 900 },
            new JournalLine { AccountId = revenue.Id, Credit = 900 },
        ]);

        var document = await new PostingService(sessionDb, new Authorizer(session), session,
            new AuditLogService(sessionDb, session, new Authorizer(session))).PostAsync(request);

        await new CancellationService(sessionDb, new Authorizer(session), session,
                new AuditLogService(sessionDb, session, new Authorizer(session)))
            .CancelAsync(new CancellationRequest(companyId, document.Id, new DateOnly(year, 1, 20), "تصحيح"));

        var entries = await new AuditLogService(sessionDb, session, new Authorizer(session))
            .QueryAsync(new AuditQuery());

        var actions = entries.OrderBy(e => e.OccurredAtUtc).Select(e => e.Action).ToList();
        Assert.Contains(AuditAction.SetupCompleted, actions);
        Assert.Contains(AuditAction.SignedIn, actions);
        Assert.Contains(AuditAction.DocumentPosted, actions);
        Assert.Contains(AuditAction.DocumentCancelled, actions);
        Assert.True(actions.IndexOf(AuditAction.DocumentPosted) < actions.IndexOf(AuditAction.DocumentCancelled));

        var stored = await sessionDb.Documents.AsNoTracking().SingleAsync();
        Assert.Equal(DocumentStatus.Cancelled, stored.Status);
        Assert.Equal(signedIn.UserId, stored.CreatedByUserId);
        Assert.Equal(signedIn.UserId, stored.CancelledByUserId);
    }

    [Fact]
    public async Task Sign_out_revokes_every_operation()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);
        var auth = TestDb.Auth(db, session);
        await auth.SignInAsync(new SignInRequest("admin", TestDb.AdministratorPassword));

        await auth.SignOutAsync();

        Assert.False(session.IsAuthenticated);
        var failure = await Assert.ThrowsAsync<BunyanException>(
            () => new PostingService(db, new Authorizer(session), session,
                new AuditLogService(db, session, new Authorizer(session))).PostAsync(t.Request()));
        Assert.Equal(BunyanError.NotAuthenticated, failure.Error);
    }

    /// <summary>مصفوفة الصلاحيات: كل دور يستطيع فقط ما سُمح له به.</summary>
    [Theory]
    [InlineData(Permission.ViewAccounting, false, false)]
    [InlineData(Permission.ViewAccounting | Permission.PostDocuments, true, false)]
    [InlineData(Permission.ViewAccounting | Permission.PostDocuments | Permission.CancelDocuments, true, true)]
    [InlineData(Permission.Administrator, true, true)]
    public async Task Permission_matrix_governs_posting_and_cancelling(
        Permission permissions, bool canPost, bool canCancel)
    {
        await using var t = await TestDb.CreateAsync();
        var session = TestDb.SessionFor(t.AdministratorId, t.CompanyA, permissions);

        if (!canPost)
        {
            var denied = await Assert.ThrowsAsync<BunyanException>(() => t.PostAsAsync(session, t.Request()));
            Assert.Equal(BunyanError.NotAuthorized, denied.Error);
            return;
        }

        var document = await t.PostAsAsync(session, t.Request());
        Assert.Equal(DocumentStatus.Posted, document.Status);

        if (!canCancel)
        {
            var denied = await Assert.ThrowsAsync<BunyanException>(() => t.CancelAsAsync(session, document.Id));
            Assert.Equal(BunyanError.NotAuthorized, denied.Error);
            return;
        }

        Assert.Equal(DocumentStatus.Cancelled, (await t.CancelAsAsync(session, document.Id)).Status);
    }

    /// <summary>لا كلمة مرور صريحة في أي عمود، ولا في سطر تدقيق.</summary>
    [Fact]
    public async Task Passwords_never_appear_in_stored_data()
    {
        await using var t = await TestDb.CreateBareAsync();
        await using (var db = t.NewContext())
            await TestDb.Setup(db).CompleteAsync(SetupRequest());

        await using (var db = t.NewContext())
        {
            var auth = TestDb.Auth(db, new UserSession());
            await auth.SignInAsync(new SignInRequest("flowadmin", AdminPassword));
            await auth.SignInAsync(new SignInRequest("flowadmin", "Wrong-Password-9"));
        }

        await using var check = t.NewContext();
        var user = await check.Users.AsNoTracking().SingleAsync();
        Assert.DoesNotContain(AdminPassword, user.PasswordHash);

        var auditDetails = await check.AuditEntries.AsNoTracking().Select(e => e.Details).ToListAsync();
        Assert.All(auditDetails, details =>
        {
            Assert.DoesNotContain(AdminPassword, details ?? "");
            Assert.DoesNotContain("Wrong-Password-9", details ?? "");
        });
    }

    [Fact]
    public async Task Session_of_one_company_cannot_touch_another_company_documents()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());

        // جلسة بشركة B وصلاحيات كاملة، والطلب يحمل رقم الشركة A: يُرفض لأن الجلسة لشركة أخرى.
        var other = TestDb.SessionFor(t.AdministratorId, t.CompanyB, Permission.Administrator);
        var failure = await Assert.ThrowsAsync<BunyanException>(() => t.CancelAsAsync(other, document.Id));

        Assert.Equal(BunyanError.CompanyMismatch, failure.Error);
        await using var db = t.NewContext();
        Assert.Equal(DocumentStatus.Posted, (await db.Documents.SingleAsync(d => d.Id == document.Id)).Status);
    }

    [Fact]
    public async Task Every_documented_action_is_actually_recorded()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var admin = TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);
        var users = TestDb.Users(db, admin);
        var roles = TestDb.Roles(db, admin);
        var audit = new AuditLogService(db, admin, new Authorizer(admin));

        var role = await roles.CreateAsync(new CreateRoleRequest("مدقق", Permission.ViewAuditLog));
        await roles.UpdatePermissionsAsync(role.Id, Permission.ViewAuditLog | Permission.ViewAccounting);
        var user = await users.CreateAsync(new CreateUserRequest("auditee", "مستخدم", "Auditee-Pass-2027", role.Id));
        await users.ResetPasswordAsync(new ResetPasswordRequest(user.Id, "Auditee-Pass-2028"));
        await users.SetActiveAsync(user.Id, false);
        await users.SetActiveAsync(user.Id, true);
        await users.ChangeRoleAsync(user.Id, (await db.Roles.SingleAsync(r => r.Name == Role.Viewer(t.CompanyA).Name)).Id);
        await roles.DeleteAsync(role.Id);

        var actions = (await audit.QueryAsync(new AuditQuery(Take: 500))).Select(e => e.Action).ToHashSet();
        foreach (var expected in new[]
                 {
                     AuditAction.RoleCreated, AuditAction.RoleUpdated, AuditAction.UserCreated,
                     AuditAction.PasswordReset, AuditAction.UserDeactivated, AuditAction.UserActivated,
                     AuditAction.UserRoleChanged, AuditAction.RoleDeleted,
                 })
            Assert.Contains(expected, actions);
    }
}
