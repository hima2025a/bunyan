namespace Bunyan.Domain;

/// <summary>تصنيف المصروف: يحدّد الحساب الذي يُحمَّل عليه.</summary>
public enum ExpenseCategory { Materials = 0, Labour = 1, Equipment = 2, Admin = 3, Other = 4 }

/// <summary>
/// مصروف نقدي أو بنكي، على مشروع أو إداري. النثريات = مصروفات نقدية من العهدة.
/// </summary>
public sealed class Expense : Entity
{
    public Guid? ProjectId { get; set; }
    public ExpenseCategory Category { get; set; }
    public DateOnly ExpenseDate { get; set; }
    public string Description { get; set; } = "";
    public long Amount { get; set; }
    public PaymentMethod Method { get; set; } = PaymentMethod.Cash;
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    public Guid DocumentId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? CreatedByUserId { get; set; }
}

public static class ExpenseRules
{
    /// <summary>حساب التصنيف في دليل الحسابات.</summary>
    public static string AccountCode(ExpenseCategory category) => category switch
    {
        ExpenseCategory.Materials => "5120",
        ExpenseCategory.Labour => "5130",
        ExpenseCategory.Equipment => "5140",
        ExpenseCategory.Admin => "5100",
        _ => "5190",
    };

    public static string AccountName(ExpenseCategory category) => category switch
    {
        ExpenseCategory.Materials => "مواد ومشتريات",
        ExpenseCategory.Labour => "أجور عمالة",
        ExpenseCategory.Equipment => "معدات وآليات",
        ExpenseCategory.Admin => "مصروفات إدارية",
        _ => "مصروفات أخرى",
    };

    public static IReadOnlyList<string> Check(string? description, long amount, DateOnly date)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(description))
            problems.Add("بيان المصروف مطلوب.");
        if (amount <= 0)
            problems.Add("المبلغ يجب أن يكون أكبر من صفر.");
        if (date == default)
            problems.Add("تاريخ المصروف مطلوب.");
        return problems;
    }
}
