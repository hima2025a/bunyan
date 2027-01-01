namespace Bunyan.Domain;

/// <summary>شيك وارد من عميل، أو صادر لمورد أو مقاول.</summary>
public enum ChequeKind { Received = 0, Issued = 1 }

/// <summary>حالة الشيك: محفظة/تحت التحصيل ← محصّل أو مرتجع أو ملغى.</summary>
public enum ChequeStatus { Pending = 0, Collected = 1, Bounced = 2, Cancelled = 3 }

/// <summary>
/// شيك: يُسجَّل بقيد أول (شيكات برسم التحصيل أو شيكات صادرة)، ثم يُحصَّل أو يُرتجع أو يُلغى بقيد ثانٍ.
/// </summary>
public sealed class Cheque : Entity
{
    public ChequeKind Kind { get; set; }
    public ChequeStatus Status { get; set; } = ChequeStatus.Pending;
    public string PartyName { get; set; } = "";
    public string ChequeNumber { get; set; } = "";
    public string BankName { get; set; } = "";
    public DateOnly DueDate { get; set; }
    public long Amount { get; set; }
    public Guid? ProjectId { get; set; }
    public string? Notes { get; set; }
    /// <summary>مستند التسجيل الأول.</summary>
    public Guid RegisterDocumentId { get; set; }
    /// <summary>مستند التحصيل أو الإرجاع أو الإلغاء.</summary>
    public Guid? SettleDocumentId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? CreatedByUserId { get; set; }
}

public static class ChequeRules
{
    public static IReadOnlyList<string> Check(string? partyName, string? chequeNumber, string? bankName, long amount, DateOnly dueDate)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(partyName))
            problems.Add("اسم الجهة (عميل أو مورد) مطلوب.");
        if (string.IsNullOrWhiteSpace(chequeNumber))
            problems.Add("رقم الشيك مطلوب.");
        if (string.IsNullOrWhiteSpace(bankName))
            problems.Add("اسم البنك مطلوب.");
        if (amount <= 0)
            problems.Add("قيمة الشيك يجب أن تكون أكبر من صفر.");
        if (dueDate == default)
            problems.Add("تاريخ استحقاق الشيك مطلوب.");
        return problems;
    }

    public static bool CanSettle(ChequeStatus status) => status == ChequeStatus.Pending;
}
