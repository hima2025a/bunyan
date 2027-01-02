using Bunyan.Application;
using Bunyan.Domain;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// مصفوفة الصلاحيات كاختبار لا كوثيقة: لكل شاشة وعملية، مستخدم بلا الصلاحية يُرفض من الخادم.
/// اختبار واحد يجمع كل الرفض حتى تظهر كل الثغرات في تشغيل واحد، لا أول واحدة.
/// </summary>
public sealed class PermissionMatrixTests
{
    /// <summary>ينفّذ العملية بجلسة بلا صلاحيات، ويسجّل كل عملية لم تُرفض أو رُفضت بخطأ غير الصلاحية.</summary>
    private static async Task RefusedAsync(string screen, Func<Task> action, List<string> failures)
    {
        try
        {
            await action();
            failures.Add($"{screen}: نُفِّذت بلا صلاحية");
        }
        catch (BunyanException failure) when (failure.Error is BunyanError.NotAuthorized or BunyanError.NotAuthenticated)
        {
            // المطلوب.
        }
        catch (Exception other)
        {
            failures.Add($"{screen}: رُفضت بخطأ غير الصلاحية ({other.GetType().Name}: {other.Message})");
        }
    }

    [Fact]
    public async Task Every_screen_refuses_a_user_without_its_permission()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var nobody = TestDb.SessionFor(Guid.CreateVersion7(), t.CompanyA, Permission.None, "بلا صلاحية");
        var authorizer = new Authorizer(nobody);
        var audit = new AuditLogService(db, nobody, authorizer);
        var posting = new PostingService(db, authorizer, nobody, audit);

        var any = Guid.CreateVersion7();
        var today = new DateOnly(2027, 1, 15);
        var failures = new List<string>();

        var projects = new ProjectService(db, authorizer, nobody, audit);
        await RefusedAsync("المشروعات: قراءة", () => projects.ListAsync(), failures);
        await RefusedAsync("المشروعات: إنشاء", () => projects.CreateAsync(new CreateProjectRequest(
            "P-X", "مشروع", "عميل", "C-X", today, 1_000_00L, today, today, null)), failures);

        var certificates = new CertificateService(db, authorizer, nobody, audit, posting);
        await RefusedAsync("المستخلصات: قراءة", () => certificates.ListAsync(), failures);
        await RefusedAsync("المستخلصات: ترحيل", () => certificates.PostAsync(any, Guid.CreateVersion7()), failures);
        await RefusedAsync("المستخلصات: اعتماد", () => certificates.ApproveAsync(any), failures);

        var purchases = new PurchaseService(db, authorizer, nobody, audit, posting);
        await RefusedAsync("المشتريات: قراءة", () => purchases.ListAsync(), failures);
        await RefusedAsync("المشتريات: ترحيل", () => purchases.PostAsync(any, Guid.CreateVersion7()), failures);

        var stores = new StoreService(db, authorizer, nobody, audit, posting);
        await RefusedAsync("المخازن: قراءة", () => stores.ItemsAsync(), failures);
        await RefusedAsync("المخازن: ترحيل", () => stores.PostAsync(any, Guid.CreateVersion7()), failures);

        var payments = new PaymentService(db, authorizer, nobody, audit, posting);
        await RefusedAsync("المدفوعات: قراءة", () => payments.ListAsync(), failures);
        await RefusedAsync("المدفوعات: أرصدة", () => payments.BalancesAsync(), failures);
        await RefusedAsync("المدفوعات: كشف حساب", () => payments.StatementAsync("جهة"), failures);
        await RefusedAsync("المدفوعات: مستندات مفتوحة", () => payments.OpenDocumentsAsync("جهة"), failures);
        await RefusedAsync("المدفوعات: إنشاء", () => payments.CreateAsync(new CreatePaymentRequest(
            "جهة", null, today, 100_00L, PaymentMethod.Cash, null, null), Guid.CreateVersion7()), failures);

        var expenses = new ExpenseService(db, authorizer, nobody, audit, posting);
        await RefusedAsync("المصروفات: قراءة", () => expenses.ListAsync(), failures);
        await RefusedAsync("المصروفات: إنشاء", () => expenses.CreateAsync(new CreateExpenseRequest(
            null, ExpenseCategory.Admin, today, "مصروف", 100_00L, PaymentMethod.Cash, null, null),
            Guid.CreateVersion7()), failures);

        var equipment = new EquipmentService(db, authorizer, nobody, audit, posting);
        await RefusedAsync("المعدات: قراءة", () => equipment.ListAsync(), failures);
        await RefusedAsync("المعدات: تسجيل تشغيل", () => equipment.RecordUsageAsync(
            new CreateEquipmentUsageRequest(any, any, today, 1, null), Guid.CreateVersion7()), failures);

        var payroll = new PayrollService(db, authorizer, nobody, audit, posting);
        await RefusedAsync("الرواتب: قراءة", () => payroll.EmployeesAsync(), failures);
        await RefusedAsync("الرواتب: ترحيل", () => payroll.PostAsync(any, Guid.CreateVersion7()), failures);

        var cheques = new ChequeService(db, authorizer, nobody, audit, posting);
        await RefusedAsync("الشيكات: قراءة", () => cheques.ListAsync(), failures);
        await RefusedAsync("الشيكات: تسجيل", () => cheques.RegisterAsync(new RegisterChequeRequest(
            ChequeKind.Received, "جهة", "123", "بنك", today, 100_00L, null, null), Guid.CreateVersion7()), failures);

        var financial = new FinancialReportService(db, authorizer, nobody);
        await RefusedAsync("التقارير المالية: ميزان المراجعة", () => financial.TrialBalanceAsync(), failures);
        await RefusedAsync("التقارير المالية: النقدية والبنك", () => financial.CashAndBankAsync(), failures);
        await RefusedAsync("التقارير المالية: إقرار الضريبة", () => financial.VatAsync(), failures);
        await RefusedAsync("التقارير المالية: أعمار الديون", () => financial.AgeingAsync(), failures);

        var closing = new ClosingService(db, authorizer, nobody, audit);
        await RefusedAsync("الإقفال: الفترات", () => closing.PeriodsAsync(2027), failures);
        await RefusedAsync("الإقفال: إقفال شهر", () => closing.CloseMonthAsync(2027, 1), failures);

        var reports = new ProjectReportService(db, authorizer, nobody);
        await RefusedAsync("تكلفة المشروع", () => reports.ProjectProfitAsync(), failures);

        var users = TestDb.Users(db, nobody);
        await RefusedAsync("المستخدمون: قراءة", () => users.ListAsync(), failures);
        await RefusedAsync("الأدوار: قراءة", () => users.ListRolesAsync(), failures);
        await RefusedAsync("سجل التدقيق", () => audit.QueryAsync(new AuditQuery()), failures);

        var parties = new PartyService(db, nobody, authorizer, audit);
        await RefusedAsync("العملاء والمقاولون: قراءة", () => parties.ListAsync(), failures);
        await RefusedAsync("العملاء والمقاولون: كشف حساب", () => parties.StatementAsync(any), failures);

        var accounts = new AccountService(db, nobody, authorizer, audit);
        await RefusedAsync("دليل الحسابات: قراءة", () => accounts.ListAsync(), failures);

        var backups = new BackupService(db, nobody, authorizer, audit);
        await RefusedAsync("النسخ الاحتياطي: سرد", () => Task.FromResult(backups.List()), failures);
        await RefusedAsync("النسخ الاحتياطي: إنشاء", () => backups.CreateAsync(), failures);

        var attachments = new AttachmentService(db, nobody, authorizer, audit);
        await RefusedAsync("المرفقات: قراءة", () => attachments.ListAsync("Certificate", any), failures);
        await RefusedAsync("المرفقات: حذف", () => attachments.DeleteAsync(any), failures);

        var approvals = new ApprovalService(db, nobody, authorizer, audit);
        await RefusedAsync("الموافقات: اعتماد فاتورة", () => approvals.ApprovePurchaseAsync(any), failures);

        var openings = new PartyOpeningService(db, nobody, authorizer, audit, posting);
        await RefusedAsync("الرصيد الافتتاحي: معاينة", () => openings.PreviewAsync(
            new PostPartyOpeningRequest(any, 100_00L, today, any)), failures);

        var cancellations = new BusinessCancellationService(db, nobody, authorizer, audit,
            new CancellationService(db, authorizer, nobody, audit));
        await RefusedAsync("إلغاء مستخلص", () => cancellations.CancelCertificateAsync(
            any, new CancelBusinessDocumentRequest(today, "سبب")), failures);

        Assert.Empty(failures);
    }
}
