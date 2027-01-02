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

    private static FinanceMovementService Movements(TestDb t, BunyanDbContext db) =>
        new(db, t.Authorizer, t.Session, t.Audit(db), new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    [Fact]
    public async Task The_customer_statement_shows_each_account_and_the_net_position()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var customer = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Customer, "CL-NET", "عميل الموقف", null, null, null));

        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-NET", "مشروع الموقف", "عميل الموقف", "C-N", new DateOnly(2027, 1, 1), 1_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null, customer.Id));

        // مستخلص عميل: محتجز ٥٪ ودفعة مقدمة ١٠٪ وضريبة ١٤٪.
        var certificates = TestDb.Certificates(db, t.Session);
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Client, "عميل الموقف",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 500, 1000, null,
            [new CertificateLineInput("أعمال", "م3", 1, 100_000_00L)], null, 1400));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        // دفعة مقدمة وردت من العميل ومحتجز حصّلناه منه: كلاهما في حسابه لا في حساب المدينين.
        await Movements(t, db).CreateAsync(new CreateMovementRequest(
            project.Id, MovementType.ClientAdvanceReceived, "عميل الموقف",
            new DateOnly(2027, 1, 5), 20_000_00L, null), Guid.CreateVersion7());
        await Movements(t, db).CreateAsync(new CreateMovementRequest(
            project.Id, MovementType.ClientRetentionReceived, "عميل الموقف",
            new DateOnly(2027, 1, 6), 5_000_00L, null), Guid.CreateVersion7());

        var statement = await parties.StatementAsync(customer.Id);

        var receivable = statement.Accounts.Single(a => a.Code == "1210");
        var retention = statement.Accounts.Single(a => a.Code == "1230");
        var advance = statement.Accounts.Single(a => a.Code == "2130");

        // المدينون: قيمة المستخلص مع الضريبة، ولا يدخلها أي محتجز أو دفعة مقدمة.
        Assert.Equal(certificate.NetValue + certificate.TaxValue, receivable.Debit);
        Assert.Equal(0, receivable.Credit);

        // المحتجز: ما احتُجز في المستخلص مدينًا، وما حُصِّل من العميل دائنًا.
        Assert.Equal(certificate.RetentionValue, retention.Debit);
        Assert.Equal(5_000_00L, retention.Credit);

        // الدفعات المقدمة: ما استُنزل من المستخلص مدينًا، وما ورد من العميل دائنًا.
        Assert.Equal(certificate.AdvanceValue, advance.Debit);
        Assert.Equal(20_000_00L, advance.Credit);

        // صافي الموقف = مجموع الحسابات، ويساوي مدينون + محتجز + دفعات مقدمة بالرصيد الصافي.
        Assert.Equal(statement.Accounts.Sum(a => a.Balance), statement.NetPosition);
        Assert.Equal(receivable.Balance + retention.Balance + advance.Balance, statement.NetPosition);

        // سطور الحركة تبقى على الحساب الأساسي وحده.
        Assert.Equal(receivable.Balance, statement.ClosingBalance);
        Assert.All(statement.Lines, line => Assert.Contains("مستخلص عميل", line.Document));
    }

    [Fact]
    public async Task The_subcontractor_statement_shows_payable_retention_and_advances_separately()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var payee = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Subcontractor, "SC-NET", "مقاول الموقف", null, null, null));

        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-SC", "مشروع المقاول", "عميل", "C-S", new DateOnly(2027, 1, 1), 1_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = TestDb.Certificates(db, t.Session);
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Subcontractor, "مقاول الموقف",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 1000, 500, null,
            [new CertificateLineInput("أعمال", "م2", 1, 50_000_00L)], payee.Id, 1400));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        await Movements(t, db).CreateAsync(new CreateMovementRequest(
            project.Id, MovementType.PayeeAdvancePaid, "مقاول الموقف",
            new DateOnly(2027, 1, 7), 2_500_00L, null), Guid.CreateVersion7());

        await Payments(t, db).CreateAsync(new CreatePaymentRequest(
            "مقاول الموقف", project.Id, new DateOnly(2027, 1, 25), 10_000_00L, PaymentMethod.Bank, null, null),
            Guid.CreateVersion7());

        var statement = await parties.StatementAsync(payee.Id);

        var payable = statement.Accounts.Single(a => a.Code == "2110");
        var retention = statement.Accounts.Single(a => a.Code == "2140");
        var advance = statement.Accounts.Single(a => a.Code == "1240");

        Assert.Equal(10_000_00L, payable.Debit);
        Assert.Equal(certificate.NetValue + certificate.TaxValue, payable.Credit);
        Assert.Equal(certificate.RetentionValue, retention.Credit);
        Assert.Equal(2_500_00L, advance.Debit);
        Assert.Equal(certificate.AdvanceValue, advance.Credit);

        Assert.Equal(statement.Accounts.Sum(a => a.Balance), statement.NetPosition);
        // موقف المقاول دائن في مجموعه: نحن المدينون له.
        Assert.True(statement.NetPosition < 0);
    }

    [Fact]
    public async Task A_party_opening_is_linked_and_shows_in_the_statement()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var customer = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Customer, "CL-OP", "عميل افتتاحي", null, null, null));

        // حساب المدينين وحساب الأرصدة الافتتاحية: الرصيد الافتتاحي يحتاجهما موجودين.
        var receivable = new Account { CompanyId = t.CompanyA, Code = "1210", Name = "مدينون" };
        var counter = new Account { CompanyId = t.CompanyA, Code = "3100", Name = "أرصدة افتتاحية" };
        db.Accounts.AddRange(receivable, counter);
        await db.SaveChangesAsync();

        var openings = new PartyOpeningService(db, t.Session, t.Authorizer, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));
        await openings.PostAsync(new PostPartyOpeningRequest(
            customer.Id, 7_500_00L, new DateOnly(2027, 1, 1), counter.Id), Guid.CreateVersion7());

        // السجل محفوظ ومربوط بالطرف وبمستنده المرحّل.
        var stored = await db.PartyOpenings.AsNoTracking().SingleAsync(o => o.PartyId == customer.Id);
        Assert.Equal(7_500_00L, stored.Amount);
        Assert.NotEqual(Guid.Empty, stored.DocumentId);

        var statement = await parties.StatementAsync(customer.Id);
        var receivableAccount = statement.Accounts.Single(a => a.Code == "1210");

        // الرصيد الافتتاحي داخل حساب المدينين، ومنه في صافي الموقف.
        Assert.Equal(7_500_00L, receivableAccount.Debit);
        Assert.Equal(7_500_00L, statement.NetPosition);
        Assert.Equal(7_500_00L, statement.ClosingBalance);
    }

    [Fact]
    public async Task The_printed_statement_by_name_gives_the_same_answer_as_the_screen()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var payee = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Subcontractor, "SC-PRN", "مقاول الطباعة", null, null, null));

        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-PRN", "مشروع الطباعة", "عميل", "C-P", new DateOnly(2027, 1, 1), 1_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = TestDb.Certificates(db, t.Session);
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Subcontractor, "مقاول الطباعة",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 1000, 500, null,
            [new CertificateLineInput("أعمال", "م2", 1, 40_000_00L)], payee.Id, 1400));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        await Movements(t, db).CreateAsync(new CreateMovementRequest(
            project.Id, MovementType.PayeeAdvancePaid, "مقاول الطباعة",
            new DateOnly(2027, 1, 8), 2_000_00L, null), Guid.CreateVersion7());

        await Payments(t, db).CreateAsync(new CreatePaymentRequest(
            "مقاول الطباعة", project.Id, new DateOnly(2027, 1, 26), 8_000_00L, PaymentMethod.Bank, "ش-1", null),
            Guid.CreateVersion7());

        var screen = await parties.StatementAsync(payee.Id);
        var printed = await parties.StatementForNameAsync("مقاول الطباعة");

        // نفس الحساب بالحرف: نفس الحسابات ونفس الأرصدة ونفس صافي الموقف ونفس السطور.
        Assert.Equal(screen.Accounts.Select(a => (a.Code, a.Debit, a.Credit, a.Balance)),
            printed.Accounts.Select(a => (a.Code, a.Debit, a.Credit, a.Balance)));
        Assert.Equal(screen.NetPosition, printed.NetPosition);
        Assert.Equal(screen.ClosingBalance, printed.ClosingBalance);
        Assert.Equal(screen.Lines.Count, printed.Lines.Count);

        // وجهة بلا سجل في الدليل تُحسب بالاسم نفسه (مدفوعات مسجّلة باسم نصّي).
        await Payments(t, db).CreateAsync(new CreatePaymentRequest(
            "مقاول بلا سجل", project.Id, new DateOnly(2027, 1, 27), 1_500_00L, PaymentMethod.Cash, null, null),
            Guid.CreateVersion7());

        var unregistered = await parties.StatementForNameAsync("مقاول بلا سجل");
        var payable = unregistered.Accounts.Single(a => a.Code == "2110");
        Assert.Equal(1_500_00L, payable.Debit);
        // دفع بلا مستخلص = رصيد مدين لنا عليه (دفعة مقدمة)، لا رصيد دائن.
        Assert.Equal(1_500_00L, unregistered.NetPosition);
    }
}
