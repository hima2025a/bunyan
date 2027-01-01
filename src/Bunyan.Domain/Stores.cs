namespace Bunyan.Domain;

/// <summary>صنف مخزني: رصيد بالمخزن ومتوسط تكلفة بالوحدة الصغرى.</summary>
public sealed class StoreItem : Entity
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal QuantityOnHand { get; set; }
    /// <summary>متوسط التكلفة للوحدة الواحدة بالوحدة الصغرى للعملة.</summary>
    public long AverageCost { get; set; }
    public bool IsActive { get; set; } = true;
}

public enum StoreDocumentKind { Receipt = 0, Issue = 1 }

public enum StoreStatus { Draft = 0, Posted = 1 }

/// <summary>
/// حركة مخزنية: توريد يزيد المخزون، أو صرف على مشروع يُخرج منه بتكلفة متوسط السعر.
/// </summary>
public sealed class StoreDocument : Entity
{
    public StoreDocumentKind Kind { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? SupplierId { get; set; }
    public DateOnly DocumentDate { get; set; }
    public StoreStatus Status { get; set; } = StoreStatus.Draft;
    public long Total { get; set; }
    public string? Notes { get; set; }
    public Guid? DocumentId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? CreatedByUserId { get; set; }
    public List<StoreLine> Lines { get; set; } = [];
}

public sealed class StoreLine : Entity
{
    public Guid StoreDocumentId { get; set; }
    public Guid ItemId { get; set; }
    public int SortOrder { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>تكلفة الوحدة وقت الترحيل.</summary>
    public long UnitCost { get; set; }
    public long Amount { get; set; }
}

public static class StoreRules
{
    public static long LineAmount(decimal quantity, long unitCost) =>
        (long)decimal.Round(quantity * unitCost, 0, MidpointRounding.AwayFromZero);

    public static IReadOnlyList<string> Check(StoreDocumentKind kind, Guid? projectId, IEnumerable<StoreLine> lines)
    {
        var problems = new List<string>();

        if (kind == StoreDocumentKind.Issue && (projectId is null || projectId == Guid.Empty))
            problems.Add("إذن الصرف يجب أن يُنسب إلى مشروع.");
        if (!lines.Any())
            problems.Add("الحركة بلا بنود.");

        foreach (var line in lines)
        {
            if (line.ItemId == Guid.Empty)
                problems.Add("كل بند يحتاج صنفًا.");
            if (line.Quantity <= 0)
                problems.Add("الكمية يجب أن تكون أكبر من صفر.");
        }

        return problems;
    }

    /// <summary>متوسط التكلفة المرجّح بعد توريد جديد.</summary>
    public static long WeightedAverage(decimal currentQuantity, long currentAverage, decimal incomingQuantity, long incomingCost)
    {
        var totalQuantity = currentQuantity + incomingQuantity;
        if (totalQuantity <= 0)
            return incomingCost;

        var totalValue = currentQuantity * currentAverage + incomingQuantity * incomingCost;
        return (long)decimal.Round(totalValue / totalQuantity, 0, MidpointRounding.AwayFromZero);
    }
}
