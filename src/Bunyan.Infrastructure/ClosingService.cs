using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// الإقفال السنوي والشهري. لا يُنشئ قيودًا: القيود المُرحَّلة تبقى كما هي،
/// والأرصدة تُقرأ من الدفتر. الإقفال يمنع الترحيل في الفترة ويوثّق العملية في سجل التدقيق.
/// </summary>
public sealed class ClosingService(BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit)
    : IClosingService
{
    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<FiscalPeriodView>> PeriodsAsync(int year, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);
        return await db.FiscalPeriods.AsNoTracking()
            .Where(p => p.CompanyId == CompanyId && p.Year == year)
            .OrderBy(p => p.Month)
            .Select(p => new FiscalPeriodView(p.Year, p.Month, p.IsClosed))
            .ToListAsync(ct);
    }

    public async Task CloseMonthAsync(int year, int month, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.CancelDocuments);

        var period = await EnsurePeriodAsync(year, month, ct);
        if (period.IsClosed)
            throw new BunyanException(BunyanError.InvalidRequest, "الفترة مقفلة بالفعل.");

        period.IsClosed = true;
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.PeriodClosed, "FiscalPeriod", period.Id,
            $"إقفال {year}/{month}"), ct);
    }

    public async Task ReopenMonthAsync(int year, int month, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.CancelDocuments);

        var period = await db.FiscalPeriods
            .SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Year == year && p.Month == month, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "الفترة غير موجودة.");

        if (!period.IsClosed)
            throw new BunyanException(BunyanError.InvalidRequest, "الفترة مفتوحة بالفعل.");

        period.IsClosed = false;
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.PeriodReopened, "FiscalPeriod", period.Id,
            $"إعادة فتح {year}/{month}"), ct);
    }

    public async Task<IReadOnlyList<FiscalPeriodView>> CloseYearAsync(int year, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.CancelDocuments);

        for (var month = 1; month <= 12; month++)
        {
            var period = await EnsurePeriodAsync(year, month, ct);
            period.IsClosed = true;
        }

        // السنة التالية تُفتح بشهور مفتوحة حتى يستطيع المستخدم الترحيل فيها فورًا.
        for (var month = 1; month <= 12; month++)
            await EnsurePeriodAsync(year + 1, month, ct);

        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.YearClosed, "FiscalPeriod", null,
            $"إقفال سنة {year} وفتح {year + 1}"), ct);

        return await PeriodsAsync(year, ct);
    }

    public async Task<IReadOnlyList<OpeningBalanceRow>> OpeningBalancesAsync(int year, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var startOfYear = new DateOnly(year, 1, 1);
        var rows = await (from line in db.JournalLines.AsNoTracking()
                          join entry in db.JournalEntries.AsNoTracking() on line.EntryId equals entry.Id
                          where line.CompanyId == CompanyId && entry.EntryDate < startOfYear
                          select new { line.AccountId, line.Debit, line.Credit })
            .ToListAsync(ct);

        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.CompanyId == CompanyId)
            .ToDictionaryAsync(a => a.Id, ct);

        return rows.GroupBy(r => r.AccountId)
            .Select(g => new OpeningBalanceRow(
                g.Key,
                accounts.TryGetValue(g.Key, out var account) ? account.Code : "",
                accounts.TryGetValue(g.Key, out var named) ? named.Name : "",
                g.Sum(x => x.Debit) - g.Sum(x => x.Credit)))
            .OrderBy(r => r.Code)
            .ToList();
    }

    private async Task<FiscalPeriod> EnsurePeriodAsync(int year, int month, CancellationToken ct)
    {
        var period = await db.FiscalPeriods
            .SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Year == year && p.Month == month, ct);

        if (period is not null)
            return period;

        period = new FiscalPeriod { CompanyId = CompanyId, Year = year, Month = month };
        db.FiscalPeriods.Add(period);
        await db.SaveChangesAsync(ct);
        return period;
    }
}
