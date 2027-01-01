using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>دليل العملاء والمقاولين: كيان واحد بنوعين، كود فريد داخل النوع، وصلاحيات واضحة.</summary>
public sealed class PartyTests
{
    private static PartyService Service(TestDb t, BunyanDbContext db, UserSession? session = null)
    {
        var active = session ?? t.Session;
        return new PartyService(db, active, new Authorizer(active), new AuditLogService(db, active, new Authorizer(active)));
    }

    [Fact]
    public async Task Customer_is_created_and_listed_under_its_kind()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        var customer = await service.CreateAsync(new SavePartyRequest(
            PartyKind.Customer, "C-001", "شركة الإسكان", "01000000000", "100-200-300", "القاهرة"));

        Assert.Equal(PartyKind.Customer, customer.Kind);
        Assert.True(customer.IsActive);
        Assert.Contains(await service.ListAsync(PartyKind.Customer), p => p.Id == customer.Id);
        Assert.DoesNotContain(await service.ListAsync(PartyKind.Subcontractor), p => p.Id == customer.Id);
    }

    [Fact]
    public async Task Same_code_is_allowed_in_the_other_kind_only()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        await service.CreateAsync(new SavePartyRequest(PartyKind.Customer, "100", "عميل", null, null, null));
        await service.CreateAsync(new SavePartyRequest(PartyKind.Subcontractor, "100", "مقاول", null, null, null));

        var duplicate = await Assert.ThrowsAsync<BunyanException>(() =>
            service.CreateAsync(new SavePartyRequest(PartyKind.Customer, "100", "عميل آخر", null, null, null)));
        Assert.Equal(BunyanError.InvalidRequest, duplicate.Error);
    }

    [Fact]
    public async Task Party_is_updated_and_can_be_deactivated()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        var created = await service.CreateAsync(new SavePartyRequest(
            PartyKind.Subcontractor, "S-1", "مقاول نجارة", null, null, null));

        var updated = await service.UpdateAsync(created.Id, new SavePartyRequest(
            PartyKind.Subcontractor, "S-1", "مقاول نجارة وأعمال خشب", "01111111111", null, "الجيزة"));
        Assert.Equal("مقاول نجارة وأعمال خشب", updated.Name);
        Assert.Equal("01111111111", updated.Phone);

        var stopped = await service.SetActiveAsync(created.Id, false);
        Assert.False(stopped.IsActive);
        Assert.False((await db.Parties.SingleAsync(p => p.Id == created.Id)).IsActive);
    }

    [Fact]
    public async Task Empty_code_or_name_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        var failure = await Assert.ThrowsAsync<BunyanException>(() =>
            service.CreateAsync(new SavePartyRequest(PartyKind.Customer, "  ", "", null, null, null)));
        Assert.Equal(BunyanError.InvalidRequest, failure.Error);
    }

    [Fact]
    public async Task Viewer_can_read_but_cannot_create()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var viewer = TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.ViewAccounting, "مطّلع");
        var service = Service(t, db, viewer);

        Assert.Empty(await service.ListAsync());

        var failure = await Assert.ThrowsAsync<BunyanException>(() =>
            service.CreateAsync(new SavePartyRequest(PartyKind.Customer, "C-9", "عميل", null, null, null)));
        Assert.Equal(BunyanError.NotAuthorized, failure.Error);
    }
}
