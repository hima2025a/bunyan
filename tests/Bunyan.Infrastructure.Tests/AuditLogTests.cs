using System.Data.Common;
using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>سجل التدقيق: يُكتب مع العمليات، ولا يُعدّل ولا يُحذف، ويُقرأ بصلاحية.</summary>
public sealed class AuditLogTests
{
    private static async Task<IReadOnlyList<AuditEntryView>> ReadAsync(TestDb t, AuditQuery? query = null)
    {
        await using var db = t.NewContext();
        return await t.Audit(db).QueryAsync(query ?? new AuditQuery());
    }

    [Fact]
    public async Task Posting_and_cancelling_write_audit_entries()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request(1_500));
        await t.CancelAsync(document.Id);

        var entries = await ReadAsync(t);

        Assert.Contains(entries, e => e.Action == AuditAction.DocumentPosted && e.EntityId == document.Id);
        Assert.Contains(entries, e => e.Action == AuditAction.DocumentCancelled && e.EntityId == document.Id);
        Assert.All(entries, e => Assert.Equal("مدير الاختبار", e.UserName));
        Assert.Contains(entries, e => e.Action == AuditAction.DocumentPosted && e.Details.Contains("1500"));
    }

    [Fact]
    public async Task Failed_sign_in_is_recorded_with_the_typed_name()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = new UserSession();
        var auth = TestDb.Auth(db, session);

        await auth.SignInAsync(new SignInRequest("ghost", "Wrong-Password-1"));

        var entries = await ReadAsync(t);
        var failed = Assert.Single(entries, e => e.Action == AuditAction.SignInFailed);
        Assert.Equal("ghost", failed.UserName);
        Assert.Null(failed.EntityId);
    }

    [Fact]
    public async Task Successful_sign_in_and_password_change_are_recorded()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = new UserSession();
        var auth = TestDb.Auth(db, session);

        await auth.SignInAsync(new SignInRequest("admin", TestDb.AdministratorPassword));
        await auth.ChangePasswordAsync(new ChangePasswordRequest(t.AdministratorId,
            TestDb.AdministratorPassword, "Changed-Admin-2027"));

        var entries = await ReadAsync(t);
        Assert.Contains(entries, e => e.Action == AuditAction.SignedIn);
        Assert.Contains(entries, e => e.Action == AuditAction.PasswordChanged);
    }

    [Fact]
    public async Task User_management_actions_are_recorded()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var admin = TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);
        var users = TestDb.Users(db, admin);
        var viewerRole = await db.Roles.SingleAsync(r => r.CompanyId == t.CompanyA && r.Name == Role.Viewer(t.CompanyA).Name);

        var created = await users.CreateAsync(new CreateUserRequest("audit1", "مستخدم", "Audit-Pass-2027", viewerRole.Id));
        await users.ResetPasswordAsync(new ResetPasswordRequest(created.Id, "Audit-Pass-2028"));
        await users.SetActiveAsync(created.Id, false);
        await users.ChangeRoleAsync(created.Id, (await db.Roles.SingleAsync(r => r.Name == Role.Accountant(t.CompanyA).Name)).Id);

        var entries = await ReadAsync(t);
        foreach (var action in new[]
                 {
                     AuditAction.UserCreated, AuditAction.PasswordReset,
                     AuditAction.UserDeactivated, AuditAction.UserRoleChanged,
                 })
            Assert.Contains(entries, e => e.Action == action && e.EntityId == created.Id);
    }

    [Fact]
    public async Task Setup_completion_is_recorded()
    {
        await using var t = await TestDb.CreateBareAsync();
        await using (var db = t.NewContext())
            await TestDb.Setup(db).CompleteAsync(new SetupRequest(
                "شركة التدقيق", "EG", "EGP", "admin", "المدير", "Audit-Setup-2027", "Audit-Setup-2027"));

        await using var next = t.NewContext();
        var entry = await next.AuditEntries.AsNoTracking()
            .SingleAsync(e => e.Action == AuditAction.SetupCompleted);
        Assert.Equal("admin", entry.UserName);
        Assert.Contains("شركة التدقيق", entry.Details);
    }

    [Fact]
    public async Task Reading_the_log_requires_the_permission()
    {
        await using var t = await TestDb.CreateAsync();
        await t.PostAsync(t.Request());

        await using var db = t.NewContext();
        var viewer = TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.ViewAccounting);

        var denied = await Assert.ThrowsAsync<BunyanException>(
            () => new AuditLogService(db, viewer, new Authorizer(viewer)).QueryAsync(new AuditQuery()));
        Assert.Equal(BunyanError.NotAuthorized, denied.Error);
    }

    [Fact]
    public async Task Log_cannot_be_updated_or_deleted_even_with_raw_sql()
    {
        await using var t = await TestDb.CreateAsync();
        await t.PostAsync(t.Request());
        await using var db = t.NewContext();

        await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
            "UPDATE \"AuditEntries\" SET \"Details\" = 'tampered'"));
        await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
            "DELETE FROM \"AuditEntries\""));

        Assert.NotEmpty(await db.AuditEntries.AsNoTracking().ToListAsync());
        Assert.DoesNotContain(await db.AuditEntries.AsNoTracking().ToListAsync(), e => e.Details == "tampered");
    }

    [Fact]
    public async Task Query_filters_by_action_and_user_name()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());
        await t.CancelAsync(document.Id);

        var posted = await ReadAsync(t, new AuditQuery(Action: AuditAction.DocumentPosted));
        var other = await ReadAsync(t, new AuditQuery(UserName: "لا أحد"));

        Assert.Single(posted);
        Assert.Empty(other);
    }
}

/// <summary>فشل العملية لا يترك أثرًا في السجل: السطر يُكتب داخل نفس المعاملة.</summary>
public sealed class AuditTransactionTests
{
    [Fact]
    public async Task Failed_posting_leaves_no_audit_entry()
    {
        await using var t = await TestDb.CreateAsync();

        var bad = t.Request() with
        {
            Lines =
            [
                new JournalLine { AccountId = t.CashA, Debit = 100, ProjectId = t.ProjectB },
                new JournalLine { AccountId = t.RevenueA, Credit = 100 },
            ],
        };
        await Assert.ThrowsAnyAsync<Exception>(() => t.PostAsync(bad));

        await using var db = t.NewContext();
        Assert.Equal(0, await db.AuditEntries.CountAsync(e => e.Action == AuditAction.DocumentPosted));
        Assert.Equal(0, await db.Documents.CountAsync());
    }
}
