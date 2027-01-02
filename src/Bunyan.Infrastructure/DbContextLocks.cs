using Bunyan.Application;
using Bunyan.Domain;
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

    /// <summary>
    /// يقفل صف المستند المخصَّص (مستخلص أو فاتورة مشتريات) حتى نهاية المعاملة على PostgreSQL،
    /// فلا يقرأ تخصيصان متزامنان نفس المتبقي ويصرفانه مرتين. SQLite يسمح بكاتب واحد فقط.
    /// </summary>
    public static async Task LockAllocationTargetsAsync(
        this BunyanDbContext db, IEnumerable<(PaymentDocumentKind Kind, Guid DocumentId)> targets, CancellationToken ct)
    {
        if (!db.IsPostgres())
            return;

        foreach (var (kind, documentId) in targets.Distinct())
        {
            var table = kind == PaymentDocumentKind.Certificate ? "Certificates" : "PurchaseInvoices";
            await db.Database.ExecuteSqlRawAsync(
                $"SELECT 1 FROM \"{table}\" WHERE \"Id\" = {{0}} FOR UPDATE", new object[] { documentId }, ct);
        }
    }

    /// <summary>
    /// يقفل صنف المخزن حتى نهاية المعاملة على PostgreSQL، فلا يقرأ صرفان متزامنان الرصيد نفسه
    /// ثم يكتب أحدهما فوق الآخر (فقد تحديث). SQLite يسمح بكاتب واحد فقط.
    /// </summary>
    public static async Task LockStoreItemsAsync(
        this BunyanDbContext db, IEnumerable<Guid> itemIds, CancellationToken ct)
    {
        if (!db.IsPostgres())
            return;

        foreach (var itemId in itemIds.Distinct())
            await db.Database.ExecuteSqlRawAsync(
                "SELECT 1 FROM \"StoreItems\" WHERE \"Id\" = {0} FOR UPDATE", new object[] { itemId }, ct);
    }

    /// <summary>يقفل حركة المخزن نفسها، فلا تُرحَّل مرتين بطلبين متزامنين.</summary>
    public static async Task LockStoreDocumentAsync(
        this BunyanDbContext db, Guid documentId, CancellationToken ct)
    {
        if (!db.IsPostgres())
            return;

        await db.Database.ExecuteSqlRawAsync(
            "SELECT 1 FROM \"StoreDocuments\" WHERE \"Id\" = {0} FOR UPDATE", new object[] { documentId }, ct);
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
