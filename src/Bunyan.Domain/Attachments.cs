namespace Bunyan.Domain;

/// <summary>
/// مرفق على مستند تجاري (صورة فاتورة، عقد، محضر). الملف نفسه يُحفظ على القرص،
/// وهذا السجل يحفظ وصفه ومالكه وحجمه.
/// </summary>
public sealed class Attachment : Entity
{
    /// <summary>نوع المستند المرفق به: Certificate أو PurchaseInvoice أو Payment.</summary>
    public string EntityType { get; set; } = "";
    public Guid EntityId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long ByteSize { get; set; }
    /// <summary>مسار نسبي داخل مجلد المرفقات، لا مسار مطلق على الجهاز.</summary>
    public string StorageKey { get; set; } = "";
    public string? Notes { get; set; }
    public DateTime UploadedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? UploadedByUserId { get; set; }
    /// <summary>معرّف عملية الرفع: إعادة إرسال نفس الطلب لا تُنشئ مرفقًا ثانيًا.</summary>
    public Guid? OperationId { get; set; }
}

public static class AttachmentRules
{
    public const long MaxBytes = 10 * 1024 * 1024;   // ١٠ ميجابايت للملف

    public static readonly string[] AllowedEntityTypes = ["Certificate", "PurchaseInvoice", "Payment"];

    public static readonly string[] AllowedExtensions =
        [".pdf", ".png", ".jpg", ".jpeg", ".webp", ".heic", ".xlsx", ".docx"];

    /// <summary>يعيد قائمة المشاكل؛ فارغة معناها المرفق صالح.</summary>
    public static IReadOnlyList<string> Check(string? entityType, Guid entityId, string? fileName, long byteSize)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(entityType) || !AllowedEntityTypes.Contains(entityType))
            problems.Add("نوع المستند غير مدعوم للمرفقات.");
        if (entityId == Guid.Empty)
            problems.Add("المستند المرفق به غير محدد.");
        if (string.IsNullOrWhiteSpace(fileName))
            problems.Add("اسم الملف مطلوب.");
        else if (!AllowedExtensions.Contains(Path.GetExtension(fileName).ToLowerInvariant()))
            problems.Add($"امتداد الملف غير مسموح ({string.Join("، ", AllowedExtensions)}).");
        if (byteSize <= 0)
            problems.Add("الملف فارغ.");
        else if (byteSize > MaxBytes)
            problems.Add($"حجم الملف يتجاوز {MaxBytes / (1024 * 1024)} ميجابايت.");
        return problems;
    }
}
