using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// سياسة الاعتماد واعتماد/رفض فواتير المشتريات. السياسة صف واحد لكل شركة يُنشأ عند أول قراءة.
/// منع اعتماد المستخدم لمستنده إعداد (افتراضيًا مسموح) حتى لا تُقفل شركة صغيرة نفسها خارج الترحيل،
/// والاعتماد الذاتي يُسجَّل في التدقيق على أي حال ليكون مرئيًا لاحقًا.
/// </summary>
public sealed class ApprovalService(
    BunyanDbContext db, IUserContext session, IAuthorizer authorizer, IAuditLog audit) : IApprovalService
{
    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "لا توجد شركة في الجلسة.");

    public async Task<ApprovalPolicyView> GetPolicyAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);
        return View(await LoadPolicyAsync(ct));
    }

    public Task<ApprovalPolicyView> SavePolicyAsync(SaveApprovalPolicyRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => SavePolicyCoreAsync(request, ct), ct);

    private async Task<ApprovalPolicyView> SavePolicyCoreAsync(SaveApprovalPolicyRequest request, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ManageMasterData);

        if (request.PurchaseThreshold < 0 || request.CertificateThreshold < 0)
            throw new BunyanException(BunyanError.InvalidRequest, "حد المبلغ لا يكون سالبًا.");

        var policy = await LoadPolicyAsync(ct);
        policy.PurchasesRequireApproval = request.PurchasesRequireApproval;
        policy.PurchaseThreshold = request.PurchaseThreshold;
        policy.CertificatesRequireApproval = request.CertificatesRequireApproval;
        policy.CertificateThreshold = request.CertificateThreshold;
        policy.PreventSelfApproval = request.PreventSelfApproval;

        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.ApprovalPolicyChanged, "ApprovalPolicy", policy.Id,
            $"مشتريات: {(policy.PurchasesRequireApproval ? "تحتاج اعتمادًا" : "بلا اعتماد")} من {policy.PurchaseThreshold}، "
            + $"منع الاعتماد الذاتي: {(policy.PreventSelfApproval ? "نعم" : "لا")}"), ct);

        return View(policy);
    }

    public Task<PurchaseInvoiceDetail> ApprovePurchaseAsync(Guid invoiceId, CancellationToken ct = default) =>
        db.InTransactionAsync(() => ApprovePurchaseCoreAsync(invoiceId, ct), ct);

    private async Task<PurchaseInvoiceDetail> ApprovePurchaseCoreAsync(Guid invoiceId, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ApproveDocuments);

        var invoice = await LoadInvoiceAsync(invoiceId, ct);
        if (invoice.Status == PurchaseStatus.Approved)
            throw new BunyanException(BunyanError.InvalidRequest, "الفاتورة معتمدة بالفعل.");
        if (invoice.Status != PurchaseStatus.Draft)
            throw new BunyanException(BunyanError.InvalidRequest, "لا تُعتمد الفاتورة في حالتها الحالية.");

        var policy = await LoadPolicyAsync(ct);
        var selfApproval = invoice.CreatedByUserId is { } creator && creator == session.UserId;

        if (selfApproval && policy.PreventSelfApproval)
            throw new BunyanException(BunyanError.NotAuthorized,
                "لا يمكنك اعتماد مستند أنشأته بنفسك وفق سياسة الشركة. اطلب من مستخدم آخر يحمل صلاحية الاعتماد.");

        invoice.Status = PurchaseStatus.Approved;
        invoice.ApprovedAtUtc = DateTime.UtcNow;
        invoice.ApprovedByUserId = session.UserId;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.PurchaseApproved, "PurchaseInvoice", invoice.Id,
            selfApproval ? "اعتماد ذاتي (أنشأها نفس المستخدم)" : "اعتماد"), ct);

        return await DetailAsync(invoice, ct);
    }

    public Task<PurchaseInvoiceDetail> RejectPurchaseAsync(Guid invoiceId, string reason, CancellationToken ct = default) =>
        db.InTransactionAsync(() => RejectPurchaseCoreAsync(invoiceId, reason, ct), ct);

    private async Task<PurchaseInvoiceDetail> RejectPurchaseCoreAsync(Guid invoiceId, string reason, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ApproveDocuments);

        if (string.IsNullOrWhiteSpace(reason))
            throw new BunyanException(BunyanError.InvalidRequest, "سبب الرفض مطلوب.");

        var invoice = await LoadInvoiceAsync(invoiceId, ct);
        if (invoice.Status != PurchaseStatus.Draft && invoice.Status != PurchaseStatus.Approved)
            throw new BunyanException(BunyanError.InvalidRequest, "لا تُرفض الفاتورة في حالتها الحالية.");

        invoice.Status = PurchaseStatus.Draft;
        invoice.ApprovedAtUtc = null;
        invoice.ApprovedByUserId = null;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.PurchaseRejected, "PurchaseInvoice", invoice.Id,
            reason.Trim()), ct);

        return await DetailAsync(invoice, ct);
    }

    private async Task<ApprovalPolicy> LoadPolicyAsync(CancellationToken ct)
    {
        var policy = await db.ApprovalPolicies.SingleOrDefaultAsync(p => p.CompanyId == CompanyId, ct);
        if (policy is not null)
            return policy;

        policy = new ApprovalPolicy { CompanyId = CompanyId };
        db.ApprovalPolicies.Add(policy);
        await db.SaveChangesAsync(ct);
        return policy;
    }

    private async Task<PurchaseInvoice> LoadInvoiceAsync(Guid invoiceId, CancellationToken ct) =>
        await db.PurchaseInvoices.Include(i => i.Lines)
            .SingleOrDefaultAsync(i => i.CompanyId == CompanyId && i.Id == invoiceId, ct)
        ?? throw new BunyanException(BunyanError.NotFound, "الفاتورة غير موجودة.");

    private async Task<PurchaseInvoiceDetail> DetailAsync(PurchaseInvoice invoice, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == invoice.ProjectId, ct);
        var supplier = await db.Suppliers.AsNoTracking().SingleAsync(s => s.Id == invoice.SupplierId, ct);

        return new PurchaseInvoiceDetail(
            invoice.Id, invoice.ProjectId, project.Code, project.Name, supplier.Id, supplier.Name,
            invoice.InvoiceDate, invoice.SupplierReference, invoice.Status, invoice.Total, invoice.Notes,
            invoice.DocumentId,
            invoice.Lines.OrderBy(l => l.SortOrder).Select(l => new PurchaseLineView(
                l.Id, l.Description, l.Unit, l.Quantity, l.UnitPrice, l.Amount)).ToList(),
            invoice.TaxRateBasisPoints, invoice.TaxValue);
    }

    private static ApprovalPolicyView View(ApprovalPolicy p) =>
        new(p.PurchasesRequireApproval, p.PurchaseThreshold, p.CertificatesRequireApproval,
            p.CertificateThreshold, p.PreventSelfApproval);
}
