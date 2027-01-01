namespace Bunyan.Domain;

public static class JournalRules
{
    /// <summary>القيد لازم يكون سطرين على الأقل، ومتوازن، وكل سطر مدين أو دائن.</summary>
    public static void EnsureBalanced(IReadOnlyCollection<JournalLine> lines)
    {
        if (lines.Count < 2)
            throw new InvalidOperationException("القيد يحتاج سطرين على الأقل.");

        if (lines.Any(l => l.Debit < 0 || l.Credit < 0 || (l.Debit > 0) == (l.Credit > 0)))
            throw new InvalidOperationException("كل سطر يجب أن يكون مدينًا أو دائنًا بمبلغ موجب.");

        if (lines.Sum(l => l.Debit) != lines.Sum(l => l.Credit))
            throw new InvalidOperationException("القيد غير متوازن.");
    }
}
