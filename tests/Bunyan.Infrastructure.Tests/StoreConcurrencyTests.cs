using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// المخزون تحت التزامن: صرفان متزامنان لصنف واحد لا يفقدان تحديث الرصيد،
/// وترحيل الحركة نفسها مرتين لا يخصم الكمية مرتين.
/// </summary>
public sealed class StoreConcurrencyTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static StoreService Stores(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    private static async Task<(Guid ProjectId, Guid ItemId)> SeedAsync(TestDb t, BunyanDbContext db, UserSession session)
    {
        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-STK", "مشروع المخزن", "عميل", "C-40", new DateOnly(2027, 1, 1), 1_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var stores = Stores(db, session);
        var item = await stores.CreateItemAsync(new CreateStoreItemRequest("IT-STK", "حديد", "طن"));

        // توريد ١٠٠ بمتوسط ١٠٠٫٠٠ ثم ترحيله.
        var receipt = await stores.CreateAsync(new CreateStoreDocumentRequest(
            StoreDocumentKind.Receipt, null, null, new DateOnly(2027, 1, 5), null,
            [new StoreLineInput(item.Id, 100, 100_00L)]));
        await stores.PostAsync(receipt.Id, Guid.CreateVersion7());

        return (project.Id, item.Id);
    }

    private static async Task<Guid> IssueAsync(
        TestDb t, UserSession session, Guid projectId, Guid itemId, decimal quantity)
    {
        await using var db = t.NewContext();
        var stores = Stores(db, session);
        var issue = await stores.CreateAsync(new CreateStoreDocumentRequest(
            StoreDocumentKind.Issue, projectId, null, new DateOnly(2027, 1, 10), null,
            [new StoreLineInput(itemId, quantity, 0)]));
        await stores.PostAsync(issue.Id, Guid.CreateVersion7());
        return issue.Id;
    }

    [Fact]
    public async Task Two_concurrent_issues_do_not_lose_a_quantity_update()
    {
        await using var t = await TestDb.CreateAsync();
        var session = Admin(t);
        Guid projectId;
        Guid itemId;
        await using (var db = t.NewContext())
            (projectId, itemId) = await SeedAsync(t, db, session);

        // صرف ٤٠ و٤٠ معًا من رصيد ١٠٠: المتوقع ٢٠، لا ٦٠ (فقد تحديث) ولا رصيد سالب.
        var outcomes = await Task.WhenAll(
            Task.Run(async () => { try { await IssueAsync(t, session, projectId, itemId, 40); return "ok"; } catch (Exception e) { return e.GetType().Name; } }),
            Task.Run(async () => { try { await IssueAsync(t, session, projectId, itemId, 40); return "ok"; } catch (Exception e) { return e.GetType().Name; } }));

        await using var probe = t.NewContext();
        var item = await probe.StoreItems.AsNoTracking().SingleAsync(i => i.Id == itemId);
        var posted = outcomes.Count(o => o == "ok");

        // الثابت: الرصيد = ١٠٠ ناقص ما رُحّل فعلًا، مهما كان ترتيب الفوز.
        Assert.Equal(100 - (40 * posted), item.QuantityOnHand);
        Assert.True(item.QuantityOnHand >= 0);
        Assert.Contains("ok", outcomes);
    }

    [Fact]
    public async Task Posting_the_same_store_document_twice_deducts_the_quantity_once()
    {
        await using var t = await TestDb.CreateAsync();
        var session = Admin(t);
        Guid projectId;
        Guid itemId;
        Guid issueId;
        await using (var db = t.NewContext())
        {
            (projectId, itemId) = await SeedAsync(t, db, session);
            var stores = Stores(db, session);
            var issue = await stores.CreateAsync(new CreateStoreDocumentRequest(
                StoreDocumentKind.Issue, projectId, null, new DateOnly(2027, 1, 10), null,
                [new StoreLineInput(itemId, 30, 0)]));
            issueId = issue.Id;
            await stores.PostAsync(issueId, Guid.CreateVersion7());

            // إعادة الترحيل تُرفض بحالة المستند.
            await Assert.ThrowsAsync<BunyanException>(() => stores.PostAsync(issueId, Guid.CreateVersion7()));
        }

        await using var probe = t.NewContext();
        var item = await probe.StoreItems.AsNoTracking().SingleAsync(i => i.Id == itemId);
        Assert.Equal(70, item.QuantityOnHand);
        Assert.Equal(1, await probe.StoreDocuments.CountAsync(d => d.Id == issueId && d.Status == StoreStatus.Posted));
        Assert.Equal(1, await probe.Documents.CountAsync(d => d.DocType == "STOREISS"));
    }

    [Fact]
    public async Task An_issue_beyond_the_balance_is_refused_and_changes_nothing()
    {
        await using var t = await TestDb.CreateAsync();
        var session = Admin(t);
        Guid projectId;
        Guid itemId;
        await using (var db = t.NewContext())
        {
            (projectId, itemId) = await SeedAsync(t, db, session);
            var stores = Stores(db, session);
            var issue = await stores.CreateAsync(new CreateStoreDocumentRequest(
                StoreDocumentKind.Issue, projectId, null, new DateOnly(2027, 1, 10), null,
                [new StoreLineInput(itemId, 150, 0)]));

            var failure = await Assert.ThrowsAsync<BunyanException>(() => stores.PostAsync(issue.Id, Guid.CreateVersion7()));
            Assert.Contains("لا يكفي", failure.Message);
        }

        await using var probe = t.NewContext();
        var item = await probe.StoreItems.AsNoTracking().SingleAsync(i => i.Id == itemId);
        Assert.Equal(100, item.QuantityOnHand);
        Assert.Equal(0, await probe.Documents.CountAsync(d => d.DocType == "STOREISS"));
    }
}
