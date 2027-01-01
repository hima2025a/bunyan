namespace Bunyan.Domain;

/// <summary>
/// سياسة الاعتماد للشركة: هل تُشترط الموافقة قبل الترحيل، ومن أي مبلغ، وهل يُمنع المعتمد من اعتماد مستنده.
/// القيم الافتراضية متسامحة عمدًا: شركة صغيرة بمستخدم واحد يجب ألا تُقفل نفسها خارج الترحيل.
/// </summary>
public sealed class ApprovalPolicy : Entity
{
    public bool PurchasesRequireApproval { get; set; }
    /// <summary>حد المبلغ بالوحدة الصغرى؛ صفر = كل الفواتير تحتاج اعتمادًا.</summary>
    public long PurchaseThreshold { get; set; }

    public bool CertificatesRequireApproval { get; set; } = true;
    public long CertificateThreshold { get; set; }

    /// <summary>منع المستخدم من اعتماد مستنده. الافتراضي false حتى لا تُقفل شركة صغيرة نفسها.</summary>
    public bool PreventSelfApproval { get; set; }

    /// <summary>هل تحتاج هذه الفاتورة اعتمادًا وفق السياسة؟</summary>
    public bool PurchaseNeedsApproval(long invoiceTotal) =>
        PurchasesRequireApproval && (PurchaseThreshold <= 0 || invoiceTotal >= PurchaseThreshold);
}
