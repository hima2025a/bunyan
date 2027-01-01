namespace Bunyan.Domain;

/// <summary>
/// حركة مالية على مشروع: دفعة مقدمة أو محتجز، من العميل أو إلى المقاول.
/// كل حركة تُرحَّل فورًا بقيد، فلا تبقى حركة بلا أثر محاسبي.
/// </summary>
public enum MovementType
{
    /// <summary>دفعة مقدمة وردت من العميل: تزيد النقدية وتُنشئ التزامًا علينا.</summary>
    ClientAdvanceReceived = 0,
    /// <summary>دفعة مقدمة دفعناها لمقاول: تزيد أصلًا لدينا وننقص النقدية.</summary>
    PayeeAdvancePaid = 1,
    /// <summary>محتجز حصّلناه من العميل: يزيد النقدية ويُقفل أصل المحتجز.</summary>
    ClientRetentionReceived = 2,
    /// <summary>محتجز ردّدناه لمقاول: يُنقص التزام المحتجز والنقدية.</summary>
    PayeeRetentionReleased = 3,
}

public sealed class FinanceMovement : Entity
{
    public Guid ProjectId { get; set; }
    public MovementType Type { get; set; }
    /// <summary>اسم العميل أو المقاول الذي تخصّه الحركة.</summary>
    public string PartyName { get; set; } = "";
    public DateOnly MovementDate { get; set; }
    public long Amount { get; set; }
    public string? Notes { get; set; }
    public Guid DocumentId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? CreatedByUserId { get; set; }
}

public static class MovementRules
{
    public static bool IsClientSide(MovementType type) =>
        type is MovementType.ClientAdvanceReceived or MovementType.ClientRetentionReceived;

    public static IReadOnlyList<string> Check(MovementType type, string? partyName, long amount, Guid projectId)
    {
        var problems = new List<string>();
        if (projectId == Guid.Empty)
            problems.Add("الحركة يجب أن تُنسب إلى مشروع.");
        if (string.IsNullOrWhiteSpace(partyName))
            problems.Add("اسم الجهة (عميل أو مقاول) مطلوب.");
        if (amount <= 0)
            problems.Add("المبلغ يجب أن يكون أكبر من صفر.");
        return problems;
    }
}
