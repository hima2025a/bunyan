using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// الإلغاء التجاري: حالة المستند وقيده يُلغيان معًا. المستخلص/الفاتورة المُرحّلة تُلغى بقيد عكسي
/// (خدمة الإلغاء المحاسبية)، والمسودة أو المعتمدة تُلغى بحالة فقط. السبب مطلوب في الحالتين.
/// </summary>
public sealed class BusinessCancellationService(
    BunyanDbContext db, IUserContext session, IAuthorizer authorizer, IAuditLog audit,
    ICancellationService cancellation) : IBusinessCancellationService
{
    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "لا توجد شركة في الجلسة.");

    public Task<CertificateDetail> CancelCertificateAsync(
        Guid certificateId, CancelBusinessDocumentRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CancelCertificateCoreAsync(certificateId, request, ct), ct);

    private async Task<CertificateDetail> CancelCertificateCoreAsync(
        Guid certificateId, CancelBusinessDocumentRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.CancelDocuments);
        EnsureReason(request);

        var certificate = await db.Certificates.Include(c => c.Lines)
            .SingleOrDefaultAsync(c => c.CompanyId == CompanyId && c.Id == certificateId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المستخلص غير موجود.");

        if (certificate.Status == CertificateStatus.Cancelled)
            throw new BunyanException(BunyanError.AlreadyCancelled, "المستخلص ملغى بالفعل.");
        if (!CertificateRules.CanMove(certificate.Status, CertificateStatus.Cancelled))
            throw new BunyanException(BunyanError.InvalidRequest, "لا يُلغى المستخلص في حالته الحالية.");

        await EnsureNoAllocationsAsync(PaymentDocumentKind.Certificate, certificateId, "المستخلص", ct);

        if (certificate.Status == CertificateStatus.Posted)
        {
            if (certificate.DocumentId is not { } documentId)
                throw new BunyanException(BunyanError.InvalidRequest, "المستخلص المرحّل بلا مستند محاسبي.");
            if (request.ReversalDate < certificate.PeriodTo)
                throw new BunyanException(BunyanError.InvalidRequest, "تاريخ العكس قبل تاريخ المستخلص.");

            await cancellation.CancelAsync(new CancellationRequest(
                CompanyId, documentId, request.ReversalDate, request.Reason.Trim()), ct);
        }

        certificate.Status = CertificateStatus.Cancelled;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.CertificateCancelled, "Certificate", certificate.Id,
            $"{certificate.Year}/{certificate.Number} — {request.Reason.Trim()}"), ct);

        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == certificate.ProjectId, ct);
        return ToDetail(certificate, project);
    }

    public Task<PurchaseInvoiceDetail> CancelPurchaseAsync(
        Guid invoiceId, CancelBusinessDocumentRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CancelPurchaseCoreAsync(invoiceId, request, ct), ct);

    private async Task<PurchaseInvoiceDetail> CancelPurchaseCoreAsync(
        Guid invoiceId, CancelBusinessDocumentRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.CancelDocuments);
        EnsureReason(request);

        var invoice = await db.PurchaseInvoices.Include(i => i.Lines)
            .SingleOrDefaultAsync(i => i.CompanyId == CompanyId && i.Id == invoiceId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "الفاتورة غير موجودة.");

        if (invoice.Status == PurchaseStatus.Cancelled)
            throw new BunyanException(BunyanError.AlreadyCancelled, "الفاتورة ملغاة بالفعل.");

        await EnsureNoAllocationsAsync(PaymentDocumentKind.PurchaseInvoice, invoiceId, "الفاتورة", ct);

        if (invoice.Status == PurchaseStatus.Posted)
        {
            if (invoice.DocumentId is not { } documentId)
                throw new BunyanException(BunyanError.InvalidRequest, "الفاتورة المرحّلة بلا مستند محاسبي.");
            if (request.ReversalDate < invoice.InvoiceDate)
                throw new BunyanException(BunyanError.InvalidRequest, "تاريخ العكس قبل تاريخ الفاتورة.");

            await cancellation.CancelAsync(new CancellationRequest(
                CompanyId, documentId, request.ReversalDate, request.Reason.Trim()), ct);
        }

        invoice.Status = PurchaseStatus.Cancelled;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.PurchaseCancelled, "PurchaseInvoice", invoice.Id,
            $"فاتورة {invoice.InvoiceDate:yyyy-MM-dd} — {request.Reason.Trim()}"), ct);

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

    /// <summary>
    /// لا يُلغى مستند مخصَّص عليه من دفعات: الإلغاء يترك مبلغًا مخصَّصًا معلّقًا على مستند ملغى،
    /// فرصيد الجهة يبقى غلط بدون أن يلاحظه أحد. الرسالة تسمّي المبلغ وعدد الدفعات.
    /// </summary>
    private async Task EnsureNoAllocationsAsync(
        PaymentDocumentKind kind, Guid documentRefId, string label, CancellationToken ct)
    {
        var allocations = await db.PaymentAllocations.AsNoTracking()
            .Where(a => a.CompanyId == CompanyId && a.Kind == kind && a.DocumentRefId == documentRefId)
            .ToListAsync(ct);

        if (allocations.Count == 0)
            return;

        throw new BunyanException(BunyanError.InvalidRequest,
            $"لا يمكن إلغاء {label}: عليه تخصيص من {allocations.Count} دفعة بإجمالي {allocations.Sum(a => a.Amount)}. "
            + "افكّ التخصيص أولًا ثم أعد المحاولة.");
    }

    private static void EnsureReason(CancelBusinessDocumentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new BunyanException(BunyanError.InvalidRequest, "سبب الإلغاء مطلوب.");
        if (request.ReversalDate == default)
            throw new BunyanException(BunyanError.InvalidRequest, "تاريخ العكس مطلوب.");
    }

    private static CertificateDetail ToDetail(Certificate certificate, Project project) => new(
        certificate.Id, certificate.Kind, certificate.PayeeName, certificate.ProjectId, project.Code, project.Name,
        certificate.Year, certificate.Number, certificate.PeriodFrom, certificate.PeriodTo,
        certificate.Status, certificate.RetentionBasisPoints, certificate.AdvanceBasisPoints,
        certificate.GrossValue, certificate.RetentionValue, certificate.AdvanceValue, certificate.NetValue,
        certificate.Notes, certificate.DocumentId,
        certificate.Lines.OrderBy(l => l.SortOrder).Select(l => new CertificateLineView(
            l.Id, l.SortOrder, l.Description, l.Unit, l.Quantity, l.UnitPrice, l.Amount)).ToList(),
        certificate.TaxRateBasisPoints, certificate.TaxValue);
}
