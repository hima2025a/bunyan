using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record FiscalPeriodView(int Year, int Month, bool IsClosed);

public sealed record OpeningBalanceRow(Guid AccountId, string Code, string Name, long Balance);

/// <summary>
/// الإقفال: شهر يُقفل فيُمنع الترحيل فيه، وسنة تُقفل فتُقفل شهورها وتُفتح شهور السنة التالية.
/// الأرصدة الافتتاحية تُقرأ من قيود ما قبل بداية السنة، فلا تُنشأ قيود جديدة عند الإقفال.
/// </summary>
public interface IClosingService
{
    Task<IReadOnlyList<FiscalPeriodView>> PeriodsAsync(int year, CancellationToken ct = default);
    Task CloseMonthAsync(int year, int month, CancellationToken ct = default);
    Task ReopenMonthAsync(int year, int month, CancellationToken ct = default);
    Task<IReadOnlyList<FiscalPeriodView>> CloseYearAsync(int year, CancellationToken ct = default);
    Task<IReadOnlyList<OpeningBalanceRow>> OpeningBalancesAsync(int year, CancellationToken ct = default);
}
