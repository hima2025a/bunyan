namespace Bunyan.Domain;

/// <summary>نوع المستخلص: للعميل (إيراد)، أو لمقاول فرعي/عمالة (تكلفة).</summary>
public enum CertificateKind { Client = 0, Subcontractor = 1, Labour = 2 }

/// <summary>حالة المستخلص: مسودة ← معتمد ← مُرحَّل، أو ملغى.</summary>
public enum CertificateStatus { Draft = 0, Approved = 1, Posted = 2, Cancelled = 3 }

/// <summary>
/// مستخلص العميل (شهادة الدفع): المستند التجاري الذي تُطالب به الشركة عن أعمال مشروع
/// خلال فترة. القيمة الإجمالية للأعمال تُخفَّض بالمحتجز والدفعة المقدمة، والصافي هو المستحق.
/// </summary>
public sealed class Certificate : Entity
{
    public Guid ProjectId { get; set; }
    /// <summary>للمستخلصات غير العميل: اسم المقاول الفرعي أو جهة العمالة (يبقى نصًّا كما هو).</summary>
    public string PayeeName { get; set; } = "";
    /// <summary>المقاول من دليل المقاولين إن اختير؛ الربط يُضاف بجانب الاسم النصي ولا يلغيه.</summary>
    public Guid? PayeePartyId { get; set; }
    public CertificateKind Kind { get; set; } = CertificateKind.Client;
    public int Year { get; set; }
    public long Number { get; set; }
    public DateOnly PeriodFrom { get; set; }
    public DateOnly PeriodTo { get; set; }
    public CertificateStatus Status { get; set; } = CertificateStatus.Draft;

    /// <summary>نسبة المحتجز بأجزاء من عشرة آلاف (٥٪ = 500).</summary>
    public int RetentionBasisPoints { get; set; }
    /// <summary>نسبة استرداد الدفعة المقدمة بأجزاء من عشرة آلاف.</summary>
    public int AdvanceBasisPoints { get; set; }

    /// <summary>نسبة الضريبة وقت إنشاء المستخلص بأجزاء من عشرة آلاف (١٤٪ = 1400). محفوظة على المستند.</summary>
    public int TaxRateBasisPoints { get; set; }
    /// <summary>قيمة الضريبة المحسوبة والمحفوظة وقت الإنشاء، فلا تتغيّر بتغيّر النسبة لاحقًا.</summary>
    public long TaxValue { get; set; }

    public long GrossValue { get; set; }
    public long RetentionValue { get; set; }
    public long AdvanceValue { get; set; }
    public long NetValue { get; set; }

    public string? Notes { get; set; }
    public Guid? DocumentId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ApprovedAtUtc { get; set; }
    public Guid? ApprovedByUserId { get; set; }

    public List<CertificateLine> Lines { get; set; } = [];
}

/// <summary>بند في المستخلص: وصف ووحدة وكمية وسعر وحدة، والقيمة محسوبة.</summary>
public sealed class CertificateLine : Entity
{
    public Guid CertificateId { get; set; }
    public int SortOrder { get; set; }
    public string Description { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal Quantity { get; set; }
    /// <summary>سعر الوحدة بالوحدة الصغرى للعملة.</summary>
    public long UnitPrice { get; set; }
    public long Amount { get; set; }
}

public static class CertificateRules
{
    public const int FullPercent = 10_000;

    /// <summary>قيمة البند: الكمية × سعر الوحدة، مقرّبة إلى الوحدة الصغرى.</summary>
    public static long LineAmount(decimal quantity, long unitPrice) =>
        (long)decimal.Round(quantity * unitPrice, 0, MidpointRounding.AwayFromZero);

    /// <summary>يعيد قائمة المشاكل؛ فارغة معناها أن المدخلات صالحة.</summary>
    public static IReadOnlyList<string> Check(DateOnly periodFrom, DateOnly periodTo,
        int retentionBasisPoints, int advanceBasisPoints, IEnumerable<CertificateLine> lines,
        CertificateKind kind = CertificateKind.Client, string? payeeName = null,
        int taxRateBasisPoints = 0)
    {
        var problems = new List<string>();

        if (taxRateBasisPoints is < 0 or > FullPercent)
            problems.Add("نسبة الضريبة يجب أن تكون بين ٠٪ و١٠٠٪.");

        if (periodTo < periodFrom)
            problems.Add("نهاية فترة المستخلص قبل بدايتها.");
        if (string.IsNullOrWhiteSpace(payeeName) && kind != CertificateKind.Client)
            problems.Add("اسم المقاول الفرعي أو جهة العمالة مطلوب.");
        if (retentionBasisPoints is < 0 or > FullPercent)
            problems.Add("نسبة المحتجز يجب أن تكون بين ٠٪ و١٠٠٪.");
        if (advanceBasisPoints is < 0 or > FullPercent)
            problems.Add("نسبة استرداد الدفعة المقدمة يجب أن تكون بين ٠٪ و١٠٠٪.");
        if (retentionBasisPoints + advanceBasisPoints > FullPercent)
            problems.Add("مجموع المحتجز والدفعة المقدمة يتجاوز ١٠٠٪.");

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Description))
                problems.Add("كل بند يحتاج وصفًا.");
            if (line.Quantity < 0)
                problems.Add($"كمية البند «{line.Description}» سالبة.");
            if (line.UnitPrice < 0)
                problems.Add($"سعر وحدة البند «{line.Description}» سالب.");
        }

        return problems;
    }

    /// <summary>الضريبة على قيمة الأعمال، تُحسب مرة واحدة وتُحفظ على المستخلص.</summary>
    public static long TaxAmount(long grossValue, int taxRateBasisPoints) =>
        taxRateBasisPoints <= 0
            ? 0
            : (long)decimal.Round(grossValue * (decimal)taxRateBasisPoints / FullPercent,
                0, MidpointRounding.AwayFromZero);

    /// <summary>يحسب الإجمالي والمحتجز والدفعة المقدمة والصافي من قيمة الأعمال.</summary>
    public static (long Gross, long Retention, long Advance, long Net) Totals(
        long grossValue, int retentionBasisPoints, int advanceBasisPoints)
    {
        var retention = (long)decimal.Round(grossValue * (decimal)retentionBasisPoints / FullPercent,
            0, MidpointRounding.AwayFromZero);
        var advance = (long)decimal.Round(grossValue * (decimal)advanceBasisPoints / FullPercent,
            0, MidpointRounding.AwayFromZero);
        return (grossValue, retention, advance, grossValue - retention - advance);
    }

    /// <summary>
    /// الانتقالات المسموحة فقط: المُرحَّل والملغى لا يعودان للتحرير.
    /// إلغاء المُرحَّل مسموح **بقيد عكسي فقط** (تنفّذه خدمة الإلغاء التجاري)، وليس بحذف أو تعديل.
    /// </summary>
    public static bool CanMove(CertificateStatus from, CertificateStatus to) => (from, to) switch
    {
        (CertificateStatus.Draft, CertificateStatus.Approved) => true,
        (CertificateStatus.Approved, CertificateStatus.Posted) => true,
        (CertificateStatus.Draft, CertificateStatus.Cancelled) => true,
        (CertificateStatus.Approved, CertificateStatus.Cancelled) => true,
        (CertificateStatus.Posted, CertificateStatus.Cancelled) => true,
        _ => false,
    };
}
