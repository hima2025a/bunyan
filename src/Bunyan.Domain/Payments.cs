namespace Bunyan.Domain;

public enum PaymentMethod { Cash = 0, Bank = 1 }

/// <summary>
/// سداد لمورد أو مقاول: يُخفّض المستحق عليه ويُنقص النقدية أو البنك.
/// الجهة تُحدَّد بالاسم كما في الفواتير والمستخلصات، والرصيد يُجمَّع بالاسم.
/// </summary>
public sealed class Payment : Entity
{
    public string PartyName { get; set; } = "";
    public Guid? ProjectId { get; set; }
    public DateOnly PaymentDate { get; set; }
    public long Amount { get; set; }
    public PaymentMethod Method { get; set; }
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    public Guid DocumentId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? CreatedByUserId { get; set; }
    public List<PaymentAllocation> Allocations { get; set; } = [];
}

public enum PaymentDocumentKind
{
    /// <summary>مستخلص مقاول باطن أو عمالة.</summary>
    Certificate = 0,

    /// <summary>فاتورة مشتريات.</summary>
    PurchaseInvoice = 1,
}

/// <summary>
/// تخصيص جزء من الدفعة على مستند معيّن: يجعل «المتبقي على المستند» معروفًا بدل رصيد بالاسم فقط.
/// </summary>
public sealed class PaymentAllocation : Entity
{
    public Guid PaymentId { get; set; }
    public PaymentDocumentKind Kind { get; set; }
    public Guid DocumentRefId { get; set; }
    public long Amount { get; set; }
}

public static class PaymentRules
{
    public static IReadOnlyList<string> Check(string? partyName, long amount, DateOnly date)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(partyName))
            problems.Add("اسم الجهة المدفوع لها مطلوب.");
        if (amount <= 0)
            problems.Add("المبلغ يجب أن يكون أكبر من صفر.");
        if (date == default)
            problems.Add("تاريخ السداد مطلوب.");
        return problems;
    }
}
