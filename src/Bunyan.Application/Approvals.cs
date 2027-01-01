using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record ApprovalPolicyView(
    bool PurchasesRequireApproval, long PurchaseThreshold,
    bool CertificatesRequireApproval, long CertificateThreshold,
    bool PreventSelfApproval);

public sealed record SaveApprovalPolicyRequest(
    bool PurchasesRequireApproval, long PurchaseThreshold,
    bool CertificatesRequireApproval, long CertificateThreshold,
    bool PreventSelfApproval);

/// <summary>
/// اعتماد المستندات: سياسة بسيطة (نوع + حد مبلغ) لا محرك سير عمل، واعتماد/رفض بصلاحية مخصّصة،
/// وكل اعتماد أو رفض في سجل التدقيق.
/// </summary>
public interface IApprovalService
{
    Task<ApprovalPolicyView> GetPolicyAsync(CancellationToken ct = default);
    Task<ApprovalPolicyView> SavePolicyAsync(SaveApprovalPolicyRequest request, CancellationToken ct = default);

    /// <summary>اعتماد فاتورة مشتريات مسودة؛ يُرفض إن كانت السياسة تمنع اعتماد المستخدم لمستنده.</summary>
    Task<PurchaseInvoiceDetail> ApprovePurchaseAsync(Guid invoiceId, CancellationToken ct = default);

    /// <summary>رفض الفاتورة: ترجع مسودة، والسبب مطلوب ومسجَّل.</summary>
    Task<PurchaseInvoiceDetail> RejectPurchaseAsync(Guid invoiceId, string reason, CancellationToken ct = default);
}
