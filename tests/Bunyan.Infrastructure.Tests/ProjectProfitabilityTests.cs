using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// ربحية المشروع من القيود المرحّلة: كل مصدر تكلفة يدخل الهامش، والمادة الواحدة لا تُحتسب مرتين،
/// وإلغاء مستند يُخرج تكلفته. الأرقام هنا معروفة مسبقًا، فالتقرير يُقاس عليها لا عليها هو.
/// </summary>
public sealed class ProjectProfitabilityTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static ProjectReportService Report(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session);

    private static PostingService Posting(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)));

    [Fact]
    public async Task Every_cost_source_reaches_the_margin_with_known_figures()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);

        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-PROF", "مشروع الربحية", "عميل", "C-30", new DateOnly(2027, 1, 1), 1_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        // إيراد: مستخلص عميل ١٠٠٬٠٠٠ بلا ضريبة ولا محتجز.
        var certificates = TestDb.Certificates(db, session);
        var client = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31),
            0, 0, null, [new CertificateLineInput("أعمال", "م3", 1, 100_000_00L)]));
        await certificates.ApproveAsync(client.Id);
        await certificates.PostAsync(client.Id, Guid.CreateVersion7());

        // تكلفة مقاولين: ٣٠٬٠٠٠.
        var subcontractor = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Subcontractor, "مقاول الربحية",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
            [new CertificateLineInput("أعمال", "م2", 1, 30_000_00L)]));
        await certificates.ApproveAsync(subcontractor.Id);
        await certificates.PostAsync(subcontractor.Id, Guid.CreateVersion7());

        // مشتريات ٢٠٬٠٠٠: تدخل المخزون لا التكلفة.
        var purchases = new PurchaseService(db, new Authorizer(session), session,
            new AuditLogService(db, session, new Authorizer(session)), Posting(db, session));
        var supplier = await purchases.CreateSupplierAsync(new CreateSupplierRequest("SUP-PROF", "مورد الربحية", null, null));
        var invoice = await purchases.CreateAsync(new CreatePurchaseRequest(
            supplier.Id, project.Id, new DateOnly(2027, 1, 10), null, null,
            [new PurchaseLineInput("أسمنت", "طن", 20, 1_000_00L)]));
        await purchases.PostAsync(invoice.Id, Guid.CreateVersion7());

        var beforeIssue = (await Report(db, session).ProjectProfitAsync(project.Id)).Single();
        // المواد في المخزن ليست تكلفة مشروع بعد.
        Assert.Equal(0, beforeIssue.MaterialsCost);
        Assert.Equal(30_000_00L, beforeIssue.TotalCost);

        // صرف المواد على المشروع: الآن تصبح تكلفة، مرة واحدة.
        var stores = new StoreService(db, new Authorizer(session), session,
            new AuditLogService(db, session, new Authorizer(session)), Posting(db, session));
        var item = await stores.CreateItemAsync(new CreateStoreItemRequest("IT-PROF", "أسمنت", "طن"));
        var receipt = await stores.CreateAsync(new CreateStoreDocumentRequest(
            StoreDocumentKind.Receipt, null, supplier.Id, new DateOnly(2027, 1, 10), null,
            [new StoreLineInput(item.Id, 20, 1_000_00L)]));
        await stores.PostAsync(receipt.Id, Guid.CreateVersion7());

        var issue = await stores.CreateAsync(new CreateStoreDocumentRequest(
            StoreDocumentKind.Issue, project.Id, null, new DateOnly(2027, 1, 15), null,
            [new StoreLineInput(item.Id, 20, 1_000_00L)]));
        await stores.PostAsync(issue.Id, Guid.CreateVersion7());

        // مصروف إداري ٥٬٠٠٠، معدات ٤٬٠٠٠، رواتب ٦٬٠٠٠ على المشروع.
        var expenses = new ExpenseService(db, new Authorizer(session), session,
            new AuditLogService(db, session, new Authorizer(session)), Posting(db, session));
        await expenses.CreateAsync(new CreateExpenseRequest(project.Id, ExpenseCategory.Admin,
            new DateOnly(2027, 1, 20), "مصروف إداري", 5_000_00L, PaymentMethod.Cash, null, null),
            Guid.CreateVersion7());

        var equipment = new EquipmentService(db, new Authorizer(session), session,
            new AuditLogService(db, session, new Authorizer(session)), Posting(db, session));
        var machine = await equipment.CreateAsync(new CreateEquipmentRequest("EQ-PROF", "ونش", false, 500_00L));
        await equipment.RecordUsageAsync(new CreateEquipmentUsageRequest(
            machine.Id, project.Id, new DateOnly(2027, 1, 21), 8, null), Guid.CreateVersion7());

        var payroll = new PayrollService(db, new Authorizer(session), session,
            new AuditLogService(db, session, new Authorizer(session)), Posting(db, session));
        var worker = await payroll.CreateEmployeeAsync(new CreateEmployeeRequest("EMP-PROF", "عامل", "موقع", 6_000_00L));
        var run = await payroll.CreateRunAsync(new CreatePayrollRequest(2027, 1, null,
            [new PayrollLineInput(worker.Id, project.Id, 0, 0)]));
        await payroll.PostAsync(run.Id, Guid.CreateVersion7());

        var row = (await Report(db, session).ProjectProfitAsync(project.Id)).Single();

        Assert.Equal(100_000_00L, row.CertifiedRevenue);
        Assert.Equal(30_000_00L, row.SubcontractorCost);
        Assert.Equal(20_000_00L, row.MaterialsCost);
        Assert.Equal(6_000_00L, row.LabourCost);
        Assert.Equal(4_000_00L, row.EquipmentCost);
        Assert.Equal(5_000_00L, row.OtherCost);
        Assert.Equal(65_000_00L, row.TotalCost);
        Assert.Equal(35_000_00L, row.GrossMargin);

        // ولا تكلفة مواد مزدوجة: الشراء + الصرف = ٢٠٬٠٠٠ مرة واحدة.
        var materialLines = await db.JournalLines.AsNoTracking()
            .Where(l => l.CompanyId == t.CompanyA && l.ProjectId == project.Id)
            .Join(db.Accounts.AsNoTracking().Where(a => a.Code == "5120"),
                l => l.AccountId, a => a.Id, (l, a) => l.Debit - l.Credit)
            .SumAsync();
        Assert.Equal(20_000_00L, materialLines);
    }

    [Fact]
    public async Task Cancelling_a_posted_subcontractor_certificate_removes_its_cost()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);

        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-CAN", "مشروع الإلغاء", "عميل", "C-31", new DateOnly(2027, 1, 1), 1_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = TestDb.Certificates(db, session);
        var subcontractor = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Subcontractor, "مقاول الإلغاء",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
            [new CertificateLineInput("أعمال", "م2", 1, 12_000_00L)]));
        await certificates.ApproveAsync(subcontractor.Id);
        await certificates.PostAsync(subcontractor.Id, Guid.CreateVersion7());

        var before = (await Report(db, session).ProjectProfitAsync(project.Id)).Single();
        Assert.Equal(12_000_00L, before.TotalCost);

        var cancellations = new BusinessCancellationService(db, session, new Authorizer(session),
            new AuditLogService(db, session, new Authorizer(session)),
            new CancellationService(db, new Authorizer(session), session,
                new AuditLogService(db, session, new Authorizer(session))));
        await cancellations.CancelCertificateAsync(subcontractor.Id,
            new CancelBusinessDocumentRequest(new DateOnly(2027, 2, 5), "خطأ في الكميات"));

        var after = (await Report(db, session).ProjectProfitAsync(project.Id)).Single();
        // القيد العكسي يخصم التكلفة: لا تكلفة لمستند ملغى.
        Assert.Equal(0, after.TotalCost);
        Assert.Equal(0, after.GrossMargin);
    }
}
