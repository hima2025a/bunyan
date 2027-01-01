using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>دليل الحسابات: إضافة وتعديل بلا حذف، كود فريد، وصلاحيات واضحة.</summary>
public sealed class AccountTests
{
    private static AccountService Service(TestDb t, BunyanDbContext db, UserSession? session = null)
    {
        var active = session ?? t.Session;
        return new AccountService(db, active, new Authorizer(active), new AuditLogService(db, active, new Authorizer(active)));
    }

    [Fact]
    public async Task Account_is_created_and_listed_with_the_seeded_chart()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        var created = await service.CreateAsync(new SaveAccountRequest("3100", "أرصدة افتتاحية"));
        var all = await service.ListAsync();

        Assert.Contains(all, a => a.Id == created.Id && a.Code == "3100");
        Assert.True(all.SequenceEqual(all.OrderBy(a => a.Code)));
    }

    [Fact]
    public async Task Duplicate_code_and_non_numeric_code_are_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        await service.CreateAsync(new SaveAccountRequest("3100", "أرصدة افتتاحية"));

        var duplicate = await Assert.ThrowsAsync<BunyanException>(() =>
            service.CreateAsync(new SaveAccountRequest("3100", "حساب مكرر")));
        Assert.Equal(BunyanError.InvalidRequest, duplicate.Error);

        var notNumeric = await Assert.ThrowsAsync<BunyanException>(() =>
            service.CreateAsync(new SaveAccountRequest("A-1", "حساب بحروف")));
        Assert.Equal(BunyanError.InvalidRequest, notNumeric.Error);
    }

    [Fact]
    public async Task Account_can_be_renamed_and_stopped_from_posting_without_deleting_it()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        var created = await service.CreateAsync(new SaveAccountRequest("5150", "مصروفات أخرى"));
        var updated = await service.UpdateAsync(created.Id, new SaveAccountRequest("5150", "مصروفات متنوعة", false));

        Assert.Equal("مصروفات متنوعة", updated.Name);
        Assert.False(updated.IsPostable);
        Assert.True(await db.Accounts.AnyAsync(a => a.Id == created.Id));
    }

    [Fact]
    public async Task Viewer_cannot_change_the_chart()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var viewer = TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.ViewAccounting, "مطّلع");
        var service = Service(t, db, viewer);

        Assert.NotEmpty(await service.ListAsync());

        var failure = await Assert.ThrowsAsync<BunyanException>(() =>
            service.CreateAsync(new SaveAccountRequest("3199", "حساب")));
        Assert.Equal(BunyanError.NotAuthorized, failure.Error);
    }
}
