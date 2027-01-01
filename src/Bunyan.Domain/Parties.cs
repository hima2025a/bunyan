namespace Bunyan.Domain;

public enum PartyKind
{
    /// <summary>عميل / جهة مالكة يتعاقد معها المشروع.</summary>
    Customer = 0,

    /// <summary>مقاول باطن أو جهة تُنفّذ عملًا للمشروع.</summary>
    Subcontractor = 1,
}

/// <summary>
/// طرف تعامل: عميل أو مقاول باطن. كيان واحد للنوعين لأن بياناتهما واحدة (كود، اسم، هاتف، رقم ضريبي)،
/// والنوع يفصل بينهما في القوائم والاختيار.
/// </summary>
public sealed class Party : Entity
{
    public PartyKind Kind { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string? TaxNumber { get; set; }
    public string? Address { get; set; }
    public bool IsActive { get; set; } = true;
}

public static class PartyRules
{
    /// <summary>يعيد قائمة المشاكل؛ فارغة معناها الطرف صالح.</summary>
    public static IReadOnlyList<string> Check(string? code, string? name)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(code))
            problems.Add("كود الطرف مطلوب.");
        if (string.IsNullOrWhiteSpace(name))
            problems.Add("اسم الطرف مطلوب.");
        return problems;
    }
}
