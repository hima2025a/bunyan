using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>المشتريات: فاتورة مورد على مشروع، تُرحَّل بقيد يزيد تكلفة المشروع والتزام المورد.</summary>
public sealed class PurchaseTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static PurchaseService Service(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    private static async Task<(Guid ProjectId, Guid SupplierId)> SeedAsync(BunyanDbContext db, UserSession session)
    {
        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-BUY", "مشروع المشتريات", "عميل", "C-4", new DateOnly(2027, 1, 1), 3_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));
        var supplier = await Service(db, session).CreateSupplierAsync(
            new CreateSupplierRequest("SUP-1", "مورد الحديد", "01000000000", null));
        return (project.Id, supplier.Id);
    }

    [Fact]
    public async Task Purchase_invoice_posts_inventory_and_supplier_payable()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var (projectId, supplierId) = await SeedAsync(db, session);
        var service = Service(db, session);

        var created = await service.CreateAsync(new CreatePurchaseRequest(
            supplierId, projectId, new DateOnly(2027, 1, 20), "REF-77", null,
            [new PurchaseLineInput("حديد تسليح", "طن", 5, 20_000_00L)]));
        Assert.Equal(100_000_00L, created.Total);
        Assert.Equal(PurchaseStatus.Draft, created.Status);

        var posted = await service.PostAsync(created.Id, Guid.CreateVersion7());
        Assert.Equal(PurchaseStatus.Posted, posted.Status);

        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == posted.DocumentId);
        Assert.Equal("PURCH", document.DocType);

        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();
        Assert.Equal(100_000_00L, lines.Sum(l => l.Debit));
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));

        // الفاتورة تُدخل المخزون ١١٤٠ لا التكلفة ٥١٢٠: التكلفة تُعترف عند الصرف على المشروع.
        var inventory = await db.Accounts.AsNoTracking().SingleAsync(a => a.CompanyId == t.CompanyA && a.Code == "1140");
        Assert.Equal(100_000_00L, lines.Single(l => l.AccountId == inventory.Id).Debit);
        Assert.DoesNotContain(lines, l => l.Debit > 0 && l.AccountId != inventory.Id);
        Assert.Contains(await db.AuditEntries.AsNoTracking().ToListAsync(), e => e.Action == AuditAction.PurchasePosted);
    }

    [Fact]
    public async Task Duplicate_supplier_code_and_invalid_invoice_are_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var (projectId, supplierId) = await SeedAsync(db, session);
        var service = Service(db, session);

        var duplicate = await Assert.ThrowsAsync<BunyanException>(() => service.CreateSupplierAsync(
            new CreateSupplierRequest("SUP-1", "مورد آخر", null, null)));
        Assert.Equal(BunyanError.InvalidRequest, duplicate.Error);

        var noLines = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(new CreatePurchaseRequest(
            supplierId, projectId, new DateOnly(2027, 1, 20), null, null, [])));
        Assert.Equal(BunyanError.InvalidRequest, noLines.Error);

        var zeroQuantity = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(new CreatePurchaseRequest(
            supplierId, projectId, new DateOnly(2027, 1, 20), null, null,
            [new PurchaseLineInput("بند", "طن", 0, 100)])));
        Assert.Equal(BunyanError.InvalidRequest, zeroQuantity.Error);
    }

    [Fact]
    public async Task Posting_needs_permission_and_happens_once()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var (projectId, supplierId) = await SeedAsync(db, session);
        var service = Service(db, session);

        var created = await service.CreateAsync(new CreatePurchaseRequest(
            supplierId, projectId, new DateOnly(2027, 1, 20), null, null,
            [new PurchaseLineInput("أسمنت", "شيكارة", 100, 100_00L)]));

        var reader = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ManageMasterData);
        var denied = await Assert.ThrowsAsync<BunyanException>(
            () => Service(db, reader).PostAsync(created.Id, Guid.CreateVersion7()));
        Assert.Equal(BunyanError.NotAuthorized, denied.Error);

        await service.PostAsync(created.Id, Guid.CreateVersion7());
        var again = await Assert.ThrowsAsync<BunyanException>(
            () => service.PostAsync(created.Id, Guid.CreateVersion7()));
        Assert.Equal(BunyanError.DuplicateOperation, again.Error);
    }
}
