using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// الرصيد الافتتاحي للطرف: قيد متوازن، معاينة قبل الحفظ، ومستند مستقل مسجّل في سجل التدقيق.
/// </summary>
public sealed class PartyOpeningTests
{
    private static PartyOpeningService Openings(TestDb t, BunyanDbContext db) =>
        new(db, t.Session, t.Authorizer, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    /// <summary>دليل الحسابات كما يُنشئه التجهيز: مدينون، دائنون، وحساب أرصدة افتتاحية.</summary>
    private static async Task<Guid> OpeningAccountAsync(TestDb t)
    {
        await using var db = t.NewContext();
        var accounts = new AccountService(db, t.Session, t.Authorizer, t.Audit(db));
        await accounts.CreateAsync(new SaveAccountRequest("1210", "مدينون"));
        await accounts.CreateAsync(new SaveAccountRequest("2110", "دائنون"));
        var created = await accounts.CreateAsync(new SaveAccountRequest("3100", "أرصدة افتتاحية"));
        return created.Id;
    }

    [Fact]
    public async Task Customer_opening_debits_receivable_and_credits_the_opening_account()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var openingAccount = await OpeningAccountAsync(t);

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var customer = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Customer, "C-OP", "عميل افتتاحي", null, null, null));

        var preview = await Openings(t, db).PreviewAsync(new PostPartyOpeningRequest(
            customer.Id, 500_000, new DateOnly(2027, 1, 1), openingAccount));

        Assert.Equal(500_000, preview.TotalDebit);
        Assert.Equal(500_000, preview.TotalCredit);
        var receivable = preview.Lines.Single(l => l.AccountCode == "1210");
        Assert.Equal(500_000, receivable.Debit);
        Assert.Equal(0, receivable.Credit);
        var counter = preview.Lines.Single(l => l.AccountCode == "3100");
        Assert.Equal(500_000, counter.Credit);

        // المعاينة لا تحفظ شيئًا.
        Assert.Empty(await db.Documents.ToListAsync());
    }

    [Fact]
    public async Task Subcontractor_opening_credits_payable()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var openingAccount = await OpeningAccountAsync(t);

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var subcontractor = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Subcontractor, "S-OP", "مقاول افتتاحي", null, null, null));

        var preview = await Openings(t, db).PreviewAsync(new PostPartyOpeningRequest(
            subcontractor.Id, 250_000, new DateOnly(2027, 1, 1), openingAccount));

        Assert.Equal(250_000, preview.Lines.Single(l => l.AccountCode == "2110").Credit);
        Assert.Equal(250_000, preview.Lines.Single(l => l.AccountCode == "3100").Debit);
    }

    [Fact]
    public async Task Posting_writes_a_balanced_document_and_an_audit_entry()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var openingAccount = await OpeningAccountAsync(t);

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var customer = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Customer, "C-OP2", "عميل افتتاحي ٢", null, null, null));

        await Openings(t, db).PostAsync(new PostPartyOpeningRequest(
            customer.Id, 700_000, new DateOnly(2027, 1, 1), openingAccount, "رصيد ما قبل النظام"),
            Guid.CreateVersion7());

        await using var check = t.NewContext();
        var document = await check.Documents.SingleAsync();
        Assert.Equal("PartyOpening", document.DocType);

        var entry = await check.JournalEntries.SingleAsync(e => e.DocumentId == document.Id);
        var lines = await check.JournalLines.Where(l => l.EntryId == entry.Id).ToListAsync();
        Assert.Equal(2, lines.Count);
        Assert.Equal(700_000, lines.Sum(l => l.Debit));
        Assert.Equal(700_000, lines.Sum(l => l.Credit));

        Assert.True(await check.AuditEntries.AnyAsync(a => a.Action == AuditAction.PartyOpeningPosted));
    }

    [Fact]
    public async Task Zero_amount_or_missing_party_account_is_refused_before_anything_is_saved()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var openingAccount = await OpeningAccountAsync(t);

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var customer = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Customer, "C-OP3", "عميل افتتاحي ٣", null, null, null));

        var zero = await Assert.ThrowsAsync<BunyanException>(() => Openings(t, db).PreviewAsync(
            new PostPartyOpeningRequest(customer.Id, 0, new DateOnly(2027, 1, 1), openingAccount)));
        Assert.Equal(BunyanError.InvalidRequest, zero.Error);

        // حذف حساب مدينون من الدليل: الرصيد الافتتاحي لا يُنشأ على حساب مخترع.
        var receivable = await db.Accounts.SingleAsync(a => a.Code == "1210");
        db.Accounts.Remove(receivable);
        await db.SaveChangesAsync();

        var missing = await Assert.ThrowsAsync<BunyanException>(() => Openings(t, db).PreviewAsync(
            new PostPartyOpeningRequest(customer.Id, 100_000, new DateOnly(2027, 1, 1), openingAccount)));
        Assert.Equal(BunyanError.InvalidRequest, missing.Error);

        Assert.Empty(await db.Documents.ToListAsync());
    }
}
