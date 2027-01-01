using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>المدفوعات وأرصدة الجهات: ما استحق للمورد أو المقاول ناقص ما دُفع = الباقي.</summary>
public sealed class PaymentTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static PaymentService Service(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    private static async Task<Guid> ProjectAsync(BunyanDbContext db, UserSession session)
    {
        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-PAY", "مشروع المدفوعات", "عميل", "C-6", new DateOnly(2027, 1, 1), 4_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));
        return project.Id;
    }

    [Theory]
    [InlineData(PaymentMethod.Cash, "PAYCASH")]
    [InlineData(PaymentMethod.Bank, "PAYBANK")]
    public async Task Payment_posts_payable_against_cash_or_bank(PaymentMethod method, string docType)
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(db, session);
        var service = Service(db, session);

        var payment = await service.CreateAsync(new CreatePaymentRequest(
            "مورد الحديد", projectId, new DateOnly(2027, 1, 25), 25_000_00L, method, "REF-1", null),
            Guid.CreateVersion7());

        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == payment.DocumentId);
        Assert.Equal(docType, document.DocType);

        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();
        Assert.Equal(25_000_00L, lines.Sum(l => l.Debit));
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Contains(await db.AuditEntries.AsNoTracking().ToListAsync(), e => e.Action == AuditAction.PaymentCreated);
    }

    [Fact]
    public async Task Balances_combine_purchases_and_certificates_minus_payments()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(db, session);

        // فاتورة مشتريات مُرحَّلة لمورد الحديد.
        var purchases = new PurchaseService(db, new Authorizer(session), session,
            new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));
        var supplier = await purchases.CreateSupplierAsync(new CreateSupplierRequest("SUP-P", "مورد الحديد", null, null));
        var invoice = await purchases.CreateAsync(new CreatePurchaseRequest(
            supplier.Id, projectId, new DateOnly(2027, 1, 20), null, null,
            [new PurchaseLineInput("حديد", "طن", 5, 20_000_00L)]));
        await purchases.PostAsync(invoice.Id, Guid.CreateVersion7());

        // مستخلص مقاول مُرحَّل.
        var certificates = new CertificateService(db, new Authorizer(session), session,
            new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            projectId, CertificateKind.Subcontractor, "مقاول النجارة",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 1000, 0, null,
            [new CertificateLineInput("نجارة", "م2", 100, 500_00L)]));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        var payments = Service(db, session);
        await payments.CreateAsync(new CreatePaymentRequest(
            "مورد الحديد", projectId, new DateOnly(2027, 1, 26), 50_000_00L, PaymentMethod.Bank, null, null),
            Guid.CreateVersion7());

        var balances = await payments.BalancesAsync();

        var supplierBalance = balances.Single(b => b.PartyName == "مورد الحديد");
        Assert.Equal(100_000_00L, supplierBalance.Purchases);
        Assert.Equal(50_000_00L, supplierBalance.Paid);
        Assert.Equal(50_000_00L, supplierBalance.Outstanding);

        var payeeBalance = balances.Single(b => b.PartyName == "مقاول النجارة");
        // إجمالي المستخلص ٥٠٬٠٠٠٫٠٠، المحتجز ١٠٪ = ٥٬٠٠٠٫٠٠، فالمستحق ٤٥٬٠٠٠٫٠٠.
        Assert.Equal(45_000_00L, payeeBalance.CertificatesNet);
        Assert.Equal(5_000_00L, payeeBalance.RetentionHeld);
        Assert.Equal(45_000_00L, payeeBalance.Outstanding);
    }

    [Fact]
    public async Task Invalid_payments_are_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var service = Service(db, session);

        var zero = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(
            new CreatePaymentRequest("مورد", null, new DateOnly(2027, 1, 1), 0, PaymentMethod.Cash, null, null),
            Guid.CreateVersion7()));
        Assert.Equal(BunyanError.InvalidRequest, zero.Error);

        var noParty = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(
            new CreatePaymentRequest("  ", null, new DateOnly(2027, 1, 1), 100, PaymentMethod.Cash, null, null),
            Guid.CreateVersion7()));
        Assert.Equal(BunyanError.InvalidRequest, noParty.Error);

        var reader = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ViewAccounting);
        var denied = await Assert.ThrowsAsync<BunyanException>(() => Service(db, reader).CreateAsync(
            new CreatePaymentRequest("مورد", null, new DateOnly(2027, 1, 1), 100, PaymentMethod.Cash, null, null),
            Guid.CreateVersion7()));
        Assert.Equal(BunyanError.NotAuthorized, denied.Error);
    }
}
