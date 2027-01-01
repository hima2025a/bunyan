using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>المخازن: توريد يزيد الرصيد بمتوسط تكلفة مرجّح، وصرف على مشروع يُقيَّم بالمتوسط ولا يتجاوز الرصيد.</summary>
public sealed class StoreTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static StoreService Service(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    private static async Task<(Guid ProjectId, Guid ItemId)> SeedAsync(BunyanDbContext db, UserSession session)
    {
        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-STORE", "مشروع المخزن", "عميل", "C-5", new DateOnly(2027, 1, 1), 2_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));
        var item = await Service(db, session).CreateItemAsync(new CreateStoreItemRequest("IT-1", "أسمنت", "شيكارة"));
        return (project.Id, item.Id);
    }

    [Fact]
    public async Task Receipt_increases_stock_and_posts_inventory_against_payable()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var (_, itemId) = await SeedAsync(db, session);
        var service = Service(db, session);

        var receipt = await service.CreateAsync(new CreateStoreDocumentRequest(
            StoreDocumentKind.Receipt, null, null, new DateOnly(2027, 1, 10), null,
            [new StoreLineInput(itemId, 100, 50_00L)]));
        Assert.Equal(5_000_00L, receipt.Total);

        var posted = await service.PostAsync(receipt.Id, Guid.CreateVersion7());
        Assert.Equal(StoreStatus.Posted, posted.Status);

        var item = await db.StoreItems.AsNoTracking().SingleAsync(i => i.Id == itemId);
        Assert.Equal(100m, item.QuantityOnHand);
        Assert.Equal(50_00L, item.AverageCost);

        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == posted.DocumentId);
        Assert.Equal("STOREREC", document.DocType);
    }

    [Fact]
    public async Task Weighted_average_updates_on_second_receipt()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var (_, itemId) = await SeedAsync(db, session);
        var service = Service(db, session);

        var first = await service.CreateAsync(new CreateStoreDocumentRequest(
            StoreDocumentKind.Receipt, null, null, new DateOnly(2027, 1, 10), null,
            [new StoreLineInput(itemId, 100, 50_00L)]));
        await service.PostAsync(first.Id, Guid.CreateVersion7());

        var second = await service.CreateAsync(new CreateStoreDocumentRequest(
            StoreDocumentKind.Receipt, null, null, new DateOnly(2027, 1, 20), null,
            [new StoreLineInput(itemId, 100, 70_00L)]));
        await service.PostAsync(second.Id, Guid.CreateVersion7());

        var item = await db.StoreItems.AsNoTracking().SingleAsync(i => i.Id == itemId);
        Assert.Equal(200m, item.QuantityOnHand);
        Assert.Equal(60_00L, item.AverageCost);   // (100×50 + 100×70) / 200
    }

    [Fact]
    public async Task Issue_removes_stock_at_average_cost_and_posts_material_cost()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var (projectId, itemId) = await SeedAsync(db, session);
        var service = Service(db, session);

        var receipt = await service.CreateAsync(new CreateStoreDocumentRequest(
            StoreDocumentKind.Receipt, null, null, new DateOnly(2027, 1, 10), null,
            [new StoreLineInput(itemId, 100, 50_00L)]));
        await service.PostAsync(receipt.Id, Guid.CreateVersion7());

        var issue = await service.CreateAsync(new CreateStoreDocumentRequest(
            StoreDocumentKind.Issue, projectId, null, new DateOnly(2027, 1, 15), null,
            [new StoreLineInput(itemId, 40, 0)]));
        var posted = await service.PostAsync(issue.Id, Guid.CreateVersion7());

        Assert.Equal(2_000_00L, posted.Total);   // 40 × 50
        var item = await db.StoreItems.AsNoTracking().SingleAsync(i => i.Id == itemId);
        Assert.Equal(60m, item.QuantityOnHand);

        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == posted.DocumentId);
        Assert.Equal("STOREISS", document.DocType);
        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Equal(2_000_00L, lines.Sum(l => l.Debit));
    }

    [Fact]
    public async Task Issue_beyond_stock_is_refused_and_issue_needs_a_project()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var (projectId, itemId) = await SeedAsync(db, session);
        var service = Service(db, session);

        var receipt = await service.CreateAsync(new CreateStoreDocumentRequest(
            StoreDocumentKind.Receipt, null, null, new DateOnly(2027, 1, 10), null,
            [new StoreLineInput(itemId, 10, 50_00L)]));
        await service.PostAsync(receipt.Id, Guid.CreateVersion7());

        var tooMuch = await service.CreateAsync(new CreateStoreDocumentRequest(
            StoreDocumentKind.Issue, projectId, null, new DateOnly(2027, 1, 15), null,
            [new StoreLineInput(itemId, 11, 0)]));
        var refused = await Assert.ThrowsAsync<BunyanException>(
            () => service.PostAsync(tooMuch.Id, Guid.CreateVersion7()));
        Assert.Equal(BunyanError.InvalidRequest, refused.Error);

        var noProject = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(
            new CreateStoreDocumentRequest(StoreDocumentKind.Issue, null, null, new DateOnly(2027, 1, 15), null,
                [new StoreLineInput(itemId, 1, 0)])));
        Assert.Equal(BunyanError.InvalidRequest, noProject.Error);
    }
}
