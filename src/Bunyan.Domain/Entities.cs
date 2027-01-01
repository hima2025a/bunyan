namespace Bunyan.Domain;

public enum DocumentStatus { Draft = 0, Posted = 1, Cancelled = 2 }

public interface ICompanyOwned { Guid CompanyId { get; } }

public abstract class Entity : ICompanyOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid CompanyId { get; set; }
    public long Version { get; set; }
}

public sealed class Currency
{
    public string Code { get; set; } = "";
    public int MinorUnits { get; set; }
}

public sealed class Company
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Name { get; set; } = "";
    public string CountryCode { get; set; } = "";
    public string CurrencyCode { get; set; } = "";

    // شركة واحدة لكل تنصيب: يفرضها trg_company_singleton بعد إتمام التجهيز الأول،
    // ويرفضها SetupService قبل ذلك. لا عمود إضافي هنا.
}

public enum ProjectStatus { Planned = 0, Running = 1, Suspended = 2, Closed = 3 }

/// <summary>
/// المشروع هو محور النظام: المستندات والمصروفات والقيود والمستخلصات كلها تتبعه.
/// </summary>
public sealed class Project : Entity
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string ClientName { get; set; } = "";
    /// <summary>العميل من دليل العملاء إن اختير؛ ويبقى الاسم النصي كما هو للمشروعات القديمة.</summary>
    public Guid? CustomerId { get; set; }
    public string ContractNumber { get; set; } = "";
    public DateOnly? ContractDate { get; set; }
    /// <summary>قيمة العقد بالوحدة الصغرى للعملة.</summary>
    public long ContractValue { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? PlannedEndDate { get; set; }
    public ProjectStatus Status { get; set; } = ProjectStatus.Planned;
    public string? Notes { get; set; }
}

public static class ProjectRules
{
    /// <summary>يعيد قائمة المشاكل؛ فارغة معناها المشروع صالح.</summary>
    public static IReadOnlyList<string> Check(string? code, string? name, long contractValue,
        DateOnly? startDate, DateOnly? plannedEndDate)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(code)) problems.Add("كود المشروع مطلوب.");
        if (string.IsNullOrWhiteSpace(name)) problems.Add("اسم المشروع مطلوب.");
        if (contractValue < 0) problems.Add("قيمة العقد لا تكون سالبة.");
        if (startDate is { } start && plannedEndDate is { } end && end < start)
            problems.Add("تاريخ الانتهاء المخطط قبل تاريخ البداية.");
        return problems;
    }

    /// <summary>حالات مسموحة فقط: مشروع مغلق لا يعود قيد التنفيذ.</summary>
    public static bool CanMove(ProjectStatus from, ProjectStatus to) => from switch
    {
        ProjectStatus.Closed => false,
        _ => from != to,
    };
}

public sealed class Account : Entity
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsPostable { get; set; } = true;
}

public sealed class Document : Entity
{
    public string DocType { get; set; } = "";
    public int Year { get; set; }
    public long Number { get; set; }
    /// <summary>التاريخ المحاسبي (يوم تقويمي، بلا منطقة زمنية).</summary>
    public DateOnly DocDate { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DocumentStatus Status { get; set; }
    public Guid OperationId { get; set; }
    /// <summary>بصمة محتوى الطلب، لرفض إعادة استخدام OperationId ببيانات مختلفة.</summary>
    public string RequestHash { get; set; } = "";
    public string? CancelReason { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    /// <summary>من رحّل المستند. NULL فقط لمستندات ما قبل المرحلة الأولى.</summary>
    public Guid? CreatedByUserId { get; set; }
    /// <summary>من ألغى المستند. يُملأ في مسار الإلغاء المعتمد فقط.</summary>
    public Guid? CancelledByUserId { get; set; }
    public Guid? ProjectId { get; set; }
}

public sealed class DocumentSequence
{
    public Guid CompanyId { get; set; }
    public string DocType { get; set; } = "";
    public int Year { get; set; }
    public long LastNumber { get; set; }
}

public sealed class JournalEntry : Entity
{
    public Guid DocumentId { get; set; }
    public string EntryPurpose { get; set; } = "Post";
    public Guid? ReversesEntryId { get; set; }
    public DateOnly EntryDate { get; set; }
    /// <summary>يصبح true بعد إضافة كل السطور، ثم يُقفل القيد.</summary>
    public bool IsSealed { get; set; }
    public List<JournalLine> Lines { get; set; } = [];
}

public sealed class JournalLine : Entity
{
    public Guid EntryId { get; set; }
    public Guid AccountId { get; set; }
    public Guid? ProjectId { get; set; }
    public long Debit { get; set; }
    public long Credit { get; set; }
}

public sealed class FiscalPeriod : Entity
{
    public int Year { get; set; }
    public int Month { get; set; }
    public bool IsClosed { get; set; }
}
