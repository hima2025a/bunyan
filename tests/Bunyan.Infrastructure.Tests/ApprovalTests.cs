using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// سياسة الاعتماد: تُشترط الموافقة على نوع/مبلغ، والترحيل ممنوع قبلها، والاعتماد والرفض بصلاحية مخصّصة
/// ومسجَّلان في التدقيق. منع الاعتماد الذاتي إعداد (افتراضيًا مسموح) حتى لا تُقفل الشركة نفسها.
/// </summary>
public sealed class ApprovalTests
{
    private static ApprovalService Approvals(TestDb t, BunyanDbContext db, UserSession? session = null)
    {
        var active = session ?? t.Session;
        return new ApprovalService(db, active, new Authorizer(active), new AuditLogService(db, active, new Authorizer(active)));
    }

    private static PurchaseService Purchases(TestDb t, BunyanDbContext db) =>
        new(db, t.Authorizer, t.Session, t.Audit(db), new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    private static async Task<Guid> InvoiceAsync(TestDb t, BunyanDbContext db, long amount)
    {
        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-APP", "مشروع الاعتماد", "عميل", "C-12", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var purchases = Purchases(t, db);
        var supplier = await purchases.CreateSupplierAsync(new CreateSupplierRequest("SUP-APP", "مورد الاعتماد", null, null));
        var invoice = await purchases.CreateAsync(new CreatePurchaseRequest(
            supplier.Id, project.Id, new DateOnly(2027, 1, 20), null, null,
            [new PurchaseLineInput("بند", "طن", 1, amount)]));
        return invoice.Id;
    }

    [Fact]
    public async Task Posting_is_blocked_until_the_invoice_is_approved()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await Approvals(t, db).SavePolicyAsync(new SaveApprovalPolicyRequest(true, 0, true, 0, false));
        var invoiceId = await InvoiceAsync(t, db, 100_00L);

        var refused = await Assert.ThrowsAsync<BunyanException>(() =>
            Purchases(t, db).PostAsync(invoiceId, Guid.CreateVersion7()));
        Assert.Equal(BunyanError.InvalidRequest, refused.Error);
        Assert.Contains("اعتماد", refused.Message);

        await Approvals(t, db).ApprovePurchaseAsync(invoiceId);
        var posted = await Purchases(t, db).PostAsync(invoiceId, Guid.CreateVersion7());
        Assert.Equal(PurchaseStatus.Posted, posted.Status);
    }

    [Fact]
    public async Task Below_the_threshold_posts_without_approval()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await Approvals(t, db).SavePolicyAsync(new SaveApprovalPolicyRequest(true, 500_00L, true, 0, false));
        var invoiceId = await InvoiceAsync(t, db, 100_00L);

        var posted = await Purchases(t, db).PostAsync(invoiceId, Guid.CreateVersion7());
        Assert.Equal(PurchaseStatus.Posted, posted.Status);
    }

    [Fact]
    public async Task Self_approval_is_allowed_by_default_and_recorded_in_the_audit_log()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await Approvals(t, db).SavePolicyAsync(new SaveApprovalPolicyRequest(true, 0, true, 0, false));
        var invoiceId = await InvoiceAsync(t, db, 100_00L);

        await Approvals(t, db).ApprovePurchaseAsync(invoiceId);

        await using var check = t.NewContext();
        Assert.True(await check.AuditEntries.AnyAsync(a => a.Action == AuditAction.PurchaseApproved
                                                           && a.Details.Contains("اعتماد ذاتي")));
    }

    [Fact]
    public async Task When_self_approval_is_prevented_the_same_user_cannot_approve()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await Approvals(t, db).SavePolicyAsync(new SaveApprovalPolicyRequest(true, 0, true, 0, true));
        var invoiceId = await InvoiceAsync(t, db, 100_00L);

        var refused = await Assert.ThrowsAsync<BunyanException>(() =>
            Approvals(t, db).ApprovePurchaseAsync(invoiceId));
        Assert.Equal(BunyanError.NotAuthorized, refused.Error);

        await using var check = t.NewContext();
        Assert.Equal(PurchaseStatus.Draft, (await check.PurchaseInvoices.SingleAsync(i => i.Id == invoiceId)).Status);
    }

    [Fact]
    public async Task Rejection_returns_the_invoice_to_draft_with_a_recorded_reason()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await Approvals(t, db).SavePolicyAsync(new SaveApprovalPolicyRequest(true, 0, true, 0, false));
        var invoiceId = await InvoiceAsync(t, db, 100_00L);

        await Approvals(t, db).ApprovePurchaseAsync(invoiceId);
        var rejected = await Approvals(t, db).RejectPurchaseAsync(invoiceId, "السعر أعلى من العرض");

        Assert.Equal(PurchaseStatus.Draft, rejected.Status);
        await using var check = t.NewContext();
        Assert.True(await check.AuditEntries.AnyAsync(a => a.Action == AuditAction.PurchaseRejected
                                                           && a.Details.Contains("السعر أعلى")));
    }

    [Fact]
    public async Task User_without_the_approval_permission_cannot_approve()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await Approvals(t, db).SavePolicyAsync(new SaveApprovalPolicyRequest(true, 0, true, 0, false));
        var invoiceId = await InvoiceAsync(t, db, 100_00L);

        var accountant = TestDb.SessionFor(t.AdministratorId, t.CompanyA,
            Permission.ViewAccounting | Permission.PostDocuments, "محاسب");
        var failure = await Assert.ThrowsAsync<BunyanException>(() =>
            Approvals(t, db, accountant).ApprovePurchaseAsync(invoiceId));
        Assert.Equal(BunyanError.NotAuthorized, failure.Error);
    }
}
