namespace Bunyan.Application;

public sealed record TrialBalanceRow(Guid AccountId, string Code, string Name, long Debit, long Credit, long Balance);

public sealed record LedgerRow(
    DateOnly EntryDate, string DocType, long DocNumber, string Description, long Debit, long Credit, long RunningBalance);

public sealed record AccountBalanceRow(Guid AccountId, string Code, string Name, long Balance);

public sealed record ProjectMovementRow(
    string Group, long Debit, long Credit, long Balance);

/// <summary>عمر دين بحسب تاريخ المستند: المستندات غير المسددة تُوزَّع على فترات.</summary>
public sealed record AgeingRow(string PartyName, string Kind, long Current, long Days30, long Days60, long Days90, long Older);

/// <summary>التقارير المالية الأساسية: ميزان مراجعة، دفتر أستاذ، أرصدة نقدية وبنكية، حركة مشروع، وأعمار ديون.</summary>
/// <summary>سطر ضريبة: الحساب والحركة عليه في الفترة.</summary>
public sealed record VatReportLine(string AccountCode, string AccountName, long Debit, long Credit, long Net);

/// <summary>
/// إقرار ضريبة مبسّط: ضريبة المبيعات المستحقة (دائن) ناقص ضريبة المشتريات (مدين) في فترة.
/// الأرقام تُقرأ من القيود المرحّلة على حسابَي الضريبة، لا من نسب محفوظة في الإعدادات.
/// </summary>
public sealed record VatReport(
    DateOnly? From, DateOnly? To, long OutputVat, long InputVat, long NetDue,
    IReadOnlyList<VatReportLine> Lines);

public interface IFinancialReportService
{
    Task<VatReport> VatAsync(DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default);

    Task<IReadOnlyList<TrialBalanceRow>> TrialBalanceAsync(DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default);
    Task<IReadOnlyList<LedgerRow>> LedgerAsync(Guid accountId, DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default);
    Task<IReadOnlyList<AccountBalanceRow>> CashAndBankAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ProjectMovementRow>> ProjectMovementAsync(Guid projectId, CancellationToken ct = default);
    Task<IReadOnlyList<AgeingRow>> AgeingAsync(CancellationToken ct = default);
}
