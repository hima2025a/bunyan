using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>الشيكات: تسجيل بقيد، ثم تحصيل أو إرجاع بقيد ثانٍ، ولا خطوة ثانية على شيك محسوم.</summary>
public sealed class ChequeTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static ChequeService Service(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    private static RegisterChequeRequest Received(long amount = 20_000_00L) => new(
        ChequeKind.Received, "شركة النيل", "CHQ-1001", "البنك الأهلي", new DateOnly(2027, 2, 15), amount, null, null);

    private static RegisterChequeRequest Issued(long amount = 15_000_00L) => new(
        ChequeKind.Issued, "مورد الحديد", "CHQ-2001", "بنك مصر", new DateOnly(2027, 2, 20), amount, null, null);

    [Fact]
    public async Task Received_cheque_registers_into_collection_and_collects_into_bank()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var service = Service(db, session);

        var cheque = await service.RegisterAsync(Received(), Guid.CreateVersion7());
        Assert.Equal(ChequeStatus.Pending, cheque.Status);

        var register = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == cheque.RegisterDocumentId);
        Assert.Equal("CHQREC", register.DocType);

        var collected = await service.CollectAsync(cheque.Id, Guid.CreateVersion7());
        Assert.Equal(ChequeStatus.Collected, collected.Status);

        var settle = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == collected.SettleDocumentId);
        Assert.Equal("CHQCOLLECTED", settle.DocType);

        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == settle.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();
        var bank = await db.Accounts.AsNoTracking().SingleAsync(a => a.CompanyId == t.CompanyA && a.Code == "1120");
        Assert.Equal(20_000_00L, lines.Single(l => l.AccountId == bank.Id).Debit);

        var twice = await Assert.ThrowsAsync<BunyanException>(() => service.CollectAsync(cheque.Id, Guid.CreateVersion7()));
        Assert.Equal(BunyanError.DuplicateOperation, twice.Error);
    }

    [Fact]
    public async Task Issued_cheque_registers_against_payable_and_pays_from_bank()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var service = Service(db, session);

        var cheque = await service.RegisterAsync(Issued(), Guid.CreateVersion7());
        var register = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == cheque.RegisterDocumentId);
        Assert.Equal("CHQISS", register.DocType);

        var paid = await service.CollectAsync(cheque.Id, Guid.CreateVersion7());
        var settle = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == paid.SettleDocumentId);

        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == settle.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();
        var bank = await db.Accounts.AsNoTracking().SingleAsync(a => a.CompanyId == t.CompanyA && a.Code == "1120");
        Assert.Equal(15_000_00L, lines.Single(l => l.AccountId == bank.Id).Credit);
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
    }

    [Fact]
    public async Task Bounced_cheque_returns_to_receivable_and_totals_group()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var service = Service(db, session);

        var cheque = await service.RegisterAsync(Received(5_000_00L), Guid.CreateVersion7());
        var bounced = await service.BounceAsync(cheque.Id, Guid.CreateVersion7());
        Assert.Equal(ChequeStatus.Bounced, bounced.Status);

        var entry = await db.JournalEntries.AsNoTracking()
            .SingleAsync(e => e.DocumentId == bounced.SettleDocumentId);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();
        var receivable = await db.Accounts.AsNoTracking().SingleAsync(a => a.CompanyId == t.CompanyA && a.Code == "1210");
        Assert.Equal(5_000_00L, lines.Single(l => l.AccountId == receivable.Id).Debit);

        var totals = await service.TotalsAsync();
        Assert.Contains(totals, x => x.Kind == ChequeKind.Received && x.Status == ChequeStatus.Bounced && x.Total == 5_000_00L);
    }

    [Fact]
    public async Task Invalid_cheques_and_missing_permission_are_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var service = Service(db, session);

        var zero = await Assert.ThrowsAsync<BunyanException>(
            () => service.RegisterAsync(Received(0), Guid.CreateVersion7()));
        Assert.Equal(BunyanError.InvalidRequest, zero.Error);

        var noNumber = await Assert.ThrowsAsync<BunyanException>(
            () => service.RegisterAsync(Received() with { ChequeNumber = "  " }, Guid.CreateVersion7()));
        Assert.Equal(BunyanError.InvalidRequest, noNumber.Error);

        var reader = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ViewAccounting);
        var denied = await Assert.ThrowsAsync<BunyanException>(
            () => Service(db, reader).RegisterAsync(Received(), Guid.CreateVersion7()));
        Assert.Equal(BunyanError.NotAuthorized, denied.Error);
    }
}
