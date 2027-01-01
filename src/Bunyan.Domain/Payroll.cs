namespace Bunyan.Domain;

/// <summary>عامل أو موظف: أجر شهري أساسي، ويمكن تحميل أجره على مشروع أو على الإداري.</summary>
public sealed class Employee : Entity
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Job { get; set; } = "";
    /// <summary>الأجر الشهري بالوحدة الصغرى للعملة.</summary>
    public long MonthlySalary { get; set; }
    public bool IsActive { get; set; } = true;
}

public enum PayrollStatus { Draft = 0, Posted = 1 }

/// <summary>مسير رواتب شهر واحد؛ لا يُرحَّل مرتين ولا يتكرر لنفس الشهر.</summary>
public sealed class PayrollRun : Entity
{
    public int Year { get; set; }
    public int Month { get; set; }
    public PayrollStatus Status { get; set; } = PayrollStatus.Draft;
    public long GrossTotal { get; set; }
    public long DeductionsTotal { get; set; }
    public long NetTotal { get; set; }
    public string? Notes { get; set; }
    public Guid? DocumentId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid? CreatedByUserId { get; set; }
    public List<PayrollLine> Lines { get; set; } = [];
}

/// <summary>سطر في المسير: أجر أساسي + بدلات − استقطاعات = صافي، مع مشروع التحميل إن وُجد.</summary>
public sealed class PayrollLine : Entity
{
    public Guid PayrollRunId { get; set; }
    public Guid EmployeeId { get; set; }
    public Guid? ProjectId { get; set; }
    public int SortOrder { get; set; }
    public long BaseSalary { get; set; }
    public long Allowances { get; set; }
    public long Deductions { get; set; }
    public long Gross { get; set; }
    public long Net { get; set; }
}

public static class PayrollRules
{
    public static IReadOnlyList<string> CheckRun(int year, int month, IEnumerable<PayrollLine> lines)
    {
        var problems = new List<string>();
        if (year is < 2000 or > 2100)
            problems.Add("سنة المسير غير منطقية.");
        if (month is < 1 or > 12)
            problems.Add("شهر المسير يجب أن يكون بين ١ و١٢.");
        if (!lines.Any())
            problems.Add("المسير بلا سطور.");

        foreach (var line in lines)
        {
            if (line.BaseSalary < 0 || line.Allowances < 0 || line.Deductions < 0)
                problems.Add("قيم الأجر والبدلات والاستقطاعات لا تكون سالبة.");
            if (line.Net < 0)
                problems.Add("صافي الأجر لا يكون سالبًا.");
        }

        return problems;
    }

    /// <summary>الإجمالي = الأساسي + البدلات، والصافي = الإجمالي − الاستقطاعات.</summary>
    public static (long Gross, long Net) Line(long baseSalary, long allowances, long deductions) =>
        (baseSalary + allowances, baseSalary + allowances - deductions);
}
