namespace Bunyan.Domain;

/// <summary>مورد: جهة نشتري منها مواد أو خدمات على المشروعات.</summary>
public sealed class Supplier : Entity
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string? TaxNumber { get; set; }
    public bool IsActive { get; set; } = true;
}

public enum PurchaseStatus
{
    Draft = 0,
    Posted = 1,
    Cancelled = 2,
    /// <summary>اعتُمدت ولم تُرحَّل بعد: الترحيل يحتاج هذه الحالة حين تُشترط الموافقة.</summary>
    Approved = 3,
}

/// <summary>
/// فاتورة مشتريات على مشروع: بنود بكمية وسعر، وتُرجَّل بقيد يزيد تكلفة المشروع ويُنشئ التزامًا للمورد.
/// الضريبة غير مطبَّقة في هذه المرحلة (افتراض مكتوب في STATUS.md).
/// </summary>
public sealed class PurchaseInvoice : Entity
{
    public Guid SupplierId { get; set; }
    public Guid ProjectId { get; set; }
    public DateOnly InvoiceDate { get; set; }
    public string? SupplierReference { get; set; }
    public PurchaseStatus Status { get; set; } = PurchaseStatus.Draft;
    /// <summary>إجمالي البنود قبل الضريبة.</summary>
    public long Total { get; set; }
    /// <summary>نسبة الضريبة المحفوظة على الفاتورة بأجزاء من عشرة آلاف.</summary>
    public int TaxRateBasisPoints { get; set; }
    /// <summary>قيمة الضريبة المحسوبة والمحفوظة وقت الإنشاء.</summary>
    public long TaxValue { get; set; }
    public string? Notes { get; set; }
    public Guid? DocumentId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? CreatedByUserId { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public List<PurchaseLine> Lines { get; set; } = [];
}

public sealed class PurchaseLine : Entity
{
    public Guid InvoiceId { get; set; }
    public int SortOrder { get; set; }
    public string Description { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal Quantity { get; set; }
    /// <summary>سعر الوحدة بالوحدة الصغرى للعملة.</summary>
    public long UnitPrice { get; set; }
    public long Amount { get; set; }
}

public static class PurchaseRules
{
    public const int MaxTaxRateBasisPoints = 10_000;

    public static long LineAmount(decimal quantity, long unitPrice) =>
        (long)decimal.Round(quantity * unitPrice, 0, MidpointRounding.AwayFromZero);

    /// <summary>الضريبة تُحسب مرة واحدة وتُحفظ على المستند، ولا تُقرأ من إعداد متغيّر.</summary>
    public static long TaxAmount(long baseAmount, int taxRateBasisPoints) =>
        taxRateBasisPoints <= 0
            ? 0
            : (long)decimal.Round(baseAmount * taxRateBasisPoints / 10_000m, 0, MidpointRounding.AwayFromZero);

    public static IReadOnlyList<string> Check(string? supplierName, Guid projectId, IEnumerable<PurchaseLine> lines)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(supplierName))
            problems.Add("اسم المورد مطلوب.");
        if (projectId == Guid.Empty)
            problems.Add("الفاتورة يجب أن تُنسب إلى مشروع.");
        if (!lines.Any())
            problems.Add("الفاتورة بلا بنود.");

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Description))
                problems.Add("كل بند يحتاج وصفًا.");
            if (line.Quantity <= 0)
                problems.Add($"كمية البند «{line.Description}» يجب أن تكون أكبر من صفر.");
            if (line.UnitPrice < 0)
                problems.Add($"سعر وحدة البند «{line.Description}» سالب.");
        }

        return problems;
    }
}
