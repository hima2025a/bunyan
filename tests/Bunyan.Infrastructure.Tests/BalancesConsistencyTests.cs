using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// الأرصدة وكشوف الحساب والمستندات المفتوحة تحسب المبلغ نفسه: قيمة المستند مع ضريبتها،
/// والمحتجز يُعرض منفصلًا لا مخصومًا من المستحق. أي اختلاف بين الثلاثة يعني رصيدًا لا يطابق الكشف.
/// </summary>
public sealed class BalancesConsistencyTests
{
    private static PaymentService Payments(TestDb t, BunyanDbContext db) =>
        new(db, t.Authorizer, t.Session, t.Audit(db), new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    private static PurchaseService Purchases(TestDb t, BunyanDbContext db) =>
        new(db, t.Authorizer, t.Session, t.Audit(db), new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    [Fact]
    public async Task Balances_match_the_statement_and_carry_the_same_vat()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-BAL", "مشروع الأرصدة", "عميل", "C-7", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var purchases = Purchases(t, db);
        var supplier = await purchases.CreateSupplierAsync(new CreateSupplierRequest("SUP-B", "مورد الأرصدة", null, null));
        var invoice = await purchases.CreateAsync(new CreatePurchaseRequest(
            supplier.Id, project.Id, new DateOnly(2027, 1, 20), null, null,
            [new PurchaseLineInput("حديد", "طن", 10, 10_000_00L)], TaxRateBasisPoints: 1400));
        await purchases.PostAsync(invoice.Id, Guid.CreateVersion7());

        var certificates = TestDb.Certificates(db, t.Session);
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Subcontractor, "مقاول الأرصدة",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 1000, 0, null,
            [new CertificateLineInput("أعمال", "م2", 1, 50_000_00L)], null, 1400));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        var payments = Payments(t, db);
        await payments.CreateAsync(new CreatePaymentRequest(
            "مورد الأرصدة", project.Id, new DateOnly(2027, 1, 25), 20_000_00L, PaymentMethod.Bank, null, null),
            Guid.CreateVersion7());

        await using var probe = t.NewContext();
        var storedInvoice = await probe.PurchaseInvoices.AsNoTracking().SingleAsync(i => i.Id == invoice.Id);
        var storedCertificate = await probe.Certificates.AsNoTracking().SingleAsync(c => c.Id == certificate.Id);
        Assert.True(storedInvoice.TaxValue > 0);
        Assert.True(storedCertificate.TaxValue > 0);

        var balances = await payments.BalancesAsync();
        var supplierBalance = balances.Single(b => b.PartyName == "مورد الأرصدة");
        var payeeBalance = balances.Single(b => b.PartyName == "مقاول الأرصدة");

        // الرصيد = قيمة المستند مع الضريبة، مطابقة لما قُيّد في حساب الدائنين.
        Assert.Equal(storedInvoice.Total + storedInvoice.TaxValue, supplierBalance.Purchases);
        Assert.Equal(storedInvoice.Total + storedInvoice.TaxValue - 20_000_00L, supplierBalance.Outstanding);

        // المستخلص: الصافي بعد المحتجز والدفعة المقدمة + الضريبة، والمحتجز منفصل.
        Assert.Equal(storedCertificate.NetValue + storedCertificate.TaxValue, payeeBalance.CertificatesNet);
        Assert.Equal(storedCertificate.RetentionValue, payeeBalance.RetentionHeld);

        // كشف الحساب ينتهي إلى الرصيد نفسه (بإشارة الدائن سالبة).
        var statement = await payments.StatementAsync("مورد الأرصدة");
        Assert.NotEmpty(statement);
        Assert.Equal(-supplierBalance.Outstanding, statement[^1].Balance);

        var payeeStatement = await payments.StatementAsync("مقاول الأرصدة");
        Assert.NotEmpty(payeeStatement);
        Assert.Equal(-payeeBalance.Outstanding, payeeStatement[^1].Balance);

        // المستندات المفتوحة: المتبقي = الإجمالي مع الضريبة ناقص المخصَّص.
        var open = await payments.OpenDocumentsAsync("مورد الأرصدة");
        var openInvoice = open.Single(d => d.DocumentId == invoice.Id);
        Assert.Equal(storedInvoice.Total + storedInvoice.TaxValue, openInvoice.Total);
        Assert.Equal(0, openInvoice.Allocated);
        Assert.Equal(openInvoice.Total, openInvoice.Remaining);
    }

    [Fact]
    public async Task The_customer_statement_carries_the_vat_the_entry_booked()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var customer = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Customer, "CL-V", "عميل الضريبة", null, null, null));

        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-VAT", "مشروع الضريبة", "عميل الضريبة", "CL-V", new DateOnly(2027, 1, 1), 1_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null, customer.Id));

        var certificates = TestDb.Certificates(db, t.Session);
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Client, "عميل الضريبة",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
            [new CertificateLineInput("أعمال", "م3", 1, 100_000_00L)], null, 1400));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        var statement = await parties.StatementAsync(customer.Id);

        Assert.True(statement.Lines.Count >= 1);
        Assert.Equal(certificate.NetValue + certificate.TaxValue, statement.Lines.Sum(l => l.Debit));
        Assert.Equal(certificate.NetValue + certificate.TaxValue, statement.ClosingBalance);
    }

    [Fact]
    public async Task Retrying_a_payment_with_the_same_operation_id_creates_one_payment()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var payments = Payments(t, db);
        var operationId = Guid.CreateVersion7();

        var request = new CreatePaymentRequest(
            "مورد التكرار", null, new DateOnly(2027, 1, 15), 5_000_00L, PaymentMethod.Cash, "س-9", null);

        var first = await payments.CreateAsync(request, operationId);
        var second = await payments.CreateAsync(request, operationId);

        Assert.Equal(first.Id, second.Id);

        await using var probe = t.NewContext();
        Assert.Equal(1, await probe.Payments.CountAsync());
        Assert.Equal(1, await probe.Documents.CountAsync());
        Assert.Equal(5_000_00L, await probe.JournalLines.SumAsync(l => l.Debit));
    }
}
