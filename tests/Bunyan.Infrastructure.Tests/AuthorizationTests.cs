using System.Data.Common;
using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>الصلاحيات داخل طبقة Application، وربط الهوية بالترحيل والإلغاء.</summary>
public sealed class AuthorizationTests
{
    private static UserSession SessionWith(Guid userId, Guid companyId, Permission permissions, string name = "مستخدم")
    {
        var session = new UserSession();
        session.SignIn(new AppUser { Id = userId, CompanyId = companyId, DisplayName = name }, permissions);
        return session;
    }

    [Fact]
    public async Task Posting_without_the_permission_is_rejected_before_any_change()
    {
        await using var t = await TestDb.CreateAsync();
        var viewer = SessionWith(t.AdministratorId, t.CompanyA, Permission.ViewAccounting, "مطّلع");

        var failure = await Assert.ThrowsAsync<BunyanException>(() => t.PostAsAsync(viewer, t.Request()));

        Assert.Equal(BunyanError.NotAuthorized, failure.Error);
        await using var db = t.NewContext();
        Assert.Equal(0, await db.Documents.CountAsync());
    }

    [Fact]
    public async Task Anonymous_posting_is_rejected()
    {
        await using var t = await TestDb.CreateAsync();

        var failure = await Assert.ThrowsAsync<BunyanException>(
            () => t.PostAsAsync(new UserSession(), t.Request()));

        Assert.Equal(BunyanError.NotAuthenticated, failure.Error);
    }

    [Fact]
    public async Task Cancelling_without_the_permission_is_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());
        var viewer = SessionWith(t.AdministratorId, t.CompanyA, Permission.ViewAccounting, "مطّلع");

        var failure = await Assert.ThrowsAsync<BunyanException>(() => t.CancelAsAsync(viewer, document.Id));

        Assert.Equal(BunyanError.NotAuthorized, failure.Error);
        await using var db = t.NewContext();
        Assert.Equal(DocumentStatus.Posted, (await db.Documents.SingleAsync()).Status);
    }

    /// <summary>الهوية تُختم على المستند: من رحّل، ومن ألغى.</summary>
    [Fact]
    public async Task Posting_and_cancellation_stamp_the_user_identity()
    {
        await using var t = await TestDb.CreateAsync();

        var document = await t.PostAsync(t.Request());
        var cancelled = await t.CancelAsync(document.Id);

        Assert.Equal(t.AdministratorId, document.CreatedByUserId);
        Assert.Equal(t.AdministratorId, cancelled.CancelledByUserId);

        await using var db = t.NewContext();
        var stored = await db.Documents.AsNoTracking().SingleAsync();
        Assert.Equal(t.AdministratorId, stored.CreatedByUserId);
        Assert.Equal(t.AdministratorId, stored.CancelledByUserId);
    }

    [Fact]
    public async Task Accountant_can_post_and_cancel_but_cannot_manage_users()
    {
        await using var t = await TestDb.CreateAsync();
        var accountant = SessionWith(t.AdministratorId, t.CompanyA,
            Permission.ViewAccounting | Permission.PostDocuments | Permission.CancelDocuments, "محاسب");

        var document = await t.PostAsAsync(accountant, t.Request());
        var cancelled = await t.CancelAsAsync(accountant, document.Id);

        Assert.Equal(DocumentStatus.Cancelled, cancelled.Status);
        Assert.Throws<BunyanException>(() => new Authorizer(accountant).Ensure(Permission.ManageUsers));
    }

    [Fact]
    public async Task Posted_document_identity_columns_cannot_be_tampered_with_raw_sql()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());
        await using var db = t.NewContext();

        await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Documents\" SET \"CreatedByUserId\" = {0} WHERE \"Id\" = {1}",
            Guid.CreateVersion7(), document.Id));

        await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Documents\" SET \"CancelledByUserId\" = {0} WHERE \"Id\" = {1}",
            t.AdministratorId, document.Id));
    }

    /// <summary>مستند لمستخدم من شركة أخرى مرفوض بالمفتاح الأجنبي المركّب.</summary>
    [Fact]
    public async Task Document_cannot_reference_a_user_of_another_company()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Documents" ("Id","CompanyId","Version","DocType","Year","Number","DocDate","CreatedAtUtc","Status","OperationId","RequestHash","ProjectId","CreatedByUserId")
            VALUES ({0},{1},{2},'REC',2027,{3},{4},{5},1,{6},'x',NULL,{7})
            """,
            Guid.CreateVersion7(), t.CompanyB, 0L, 900L, new DateOnly(2027, 1, 5),
            DateTime.UtcNow, Guid.CreateVersion7(), t.AdministratorId));
    }
}
