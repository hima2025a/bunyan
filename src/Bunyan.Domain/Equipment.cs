namespace Bunyan.Domain;

/// <summary>معدة أو آلية: مملوكة تُحتسب تكلفتها داخليًا، أو مستأجرة تُكلّفنا فعليًا.</summary>
public sealed class Equipment : Entity
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>مستأجرة = تكلفتها خارجة فعلًا؛ مملوكة = توزيع داخلي على المشروعات.</summary>
    public bool IsRented { get; set; }
    /// <summary>سعر الساعة بالوحدة الصغرى للعملة.</summary>
    public long HourlyRate { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>ساعات تشغيل معدة على مشروع في يوم، محسوبة بسعر الساعة وقت التسجيل.</summary>
public sealed class EquipmentUsage : Entity
{
    public Guid EquipmentId { get; set; }
    public Guid ProjectId { get; set; }
    public DateOnly UsageDate { get; set; }
    public decimal Hours { get; set; }
    public long HourlyRate { get; set; }
    public long Amount { get; set; }
    public string? Notes { get; set; }
    public Guid DocumentId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? CreatedByUserId { get; set; }
}

public static class EquipmentRules
{
    public static long Amount(decimal hours, long hourlyRate) =>
        (long)decimal.Round(hours * hourlyRate, 0, MidpointRounding.AwayFromZero);

    public static IReadOnlyList<string> Check(decimal hours, long hourlyRate, Guid projectId)
    {
        var problems = new List<string>();
        if (hours <= 0)
            problems.Add("عدد الساعات يجب أن يكون أكبر من صفر.");
        if (hourlyRate < 0)
            problems.Add("سعر الساعة لا يكون سالبًا.");
        if (projectId == Guid.Empty)
            problems.Add("التشغيل يجب أن يُنسب إلى مشروع.");
        return problems;
    }
}
