using Bunyan.Domain;

namespace Bunyan.Application;

/// <summary>طلب إلغاء مستند تجاري (مستخلص أو فاتورة مشتريات) مع السبب وتاريخ العكس.</summary>
public sealed record CancelBusinessDocumentRequest(DateOnly ReversalDate, string Reason);

/// <summary>
/// إلغاء المستندات التجارية من الشاشة: المسودة تُلغى بحالة فقط، والمرحّل يُلغى بقيد عكسي
/// عبر خدمة الإلغاء المحاسبية ثم تُحدَّث حالته — فلا يبقى مستند «مرحّل» بلا قيد.
/// </summary>
public interface IBusinessCancellationService
{
    Task<CertificateDetail> CancelCertificateAsync(Guid certificateId, CancelBusinessDocumentRequest request,
        CancellationToken ct = default);

    Task<PurchaseInvoiceDetail> CancelPurchaseAsync(Guid invoiceId, CancelBusinessDocumentRequest request,
        CancellationToken ct = default);
}
