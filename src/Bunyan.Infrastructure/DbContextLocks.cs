using Bunyan.Application;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

internal static class DbContextLocks
{
    private static bool IsPostgres(this BunyanDbContext db) =>
        db.Database.ProviderName!.Contains("PostgreSQL", StringComparison.Ordinal);

    /// <summary>
    /// يتأكد أن فترة التاريخ مفتوحة. في PostgreSQL يقفل صف الفترة حتى نهاية المعاملة
    /// فلا تُغلق أثناء الترحيل. SQLite يسمح بكاتب واحد فقط.
    /// </summary>
    public static async Task EnsurePeriodOpenAsync(
        this BunyanDbContext db, Guid companyId, DateOnly date, CancellationToken ct)
    {
        if (db.IsPostgres())
        {
            await db.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM "FiscalPeriods"
                WHERE "CompanyId" = {companyId} AND "Year" = {date.Year} AND "Month" = {date.Month}
                FOR SHARE
                """, ct);
        }

        var open = await db.FiscalPeriods.AnyAsync(
            p => p.CompanyId == companyId && p.Year == date.Year && p.Month == date.Month && !p.IsClosed, ct);
        if (!open)
            throw new BunyanException(BunyanError.PeriodNotOpen, $"الفترة {date.Month}/{date.Year} غير مفتوحة.");
    }

    public static async Task LockDocumentAsync(
        this BunyanDbContext db, Guid companyId, Guid documentId, CancellationToken ct)
    {
        if (db.IsPostgres())
        {
            await db.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM "Documents" WHERE "CompanyId" = {companyId} AND "Id" = {documentId} FOR UPDATE
                """, ct);
        }
    }
}
