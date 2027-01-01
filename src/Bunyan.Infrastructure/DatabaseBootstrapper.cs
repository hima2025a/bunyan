using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>سبب فشل الإقلاع، حتى يُعرض للمستخدم برسالة مفهومة لا باستثناء خام.</summary>
public enum DatabaseFailure
{
    Configuration = 0,
    Connection = 1,
    Migration = 2,
    Verification = 3,
}

public sealed class DatabaseStartupException : Exception
{
    public DatabaseStartupException(DatabaseFailure failure, string title, string detail, Exception? inner = null)
        : base($"{title} {detail}".Trim(), inner)
    {
        Failure = failure;
        Title = title;
        Detail = detail;
    }

    public DatabaseFailure Failure { get; }
    /// <summary>سطر واحد يفهمه المستخدم.</summary>
    public string Title { get; }
    /// <summary>التفصيل التقني الذي يُعرض تحت السطر الأول.</summary>
    public string Detail { get; }

    public static DatabaseStartupException FromUnexpected(Exception exception) =>
        new(DatabaseFailure.Verification, "فشل غير متوقع أثناء تجهيز قاعدة البيانات.",
            exception.Message, exception);
}

/// <summary>حالة القاعدة بعد الإقلاع، تُعرض في شاشة الحالة.</summary>
public sealed record DatabaseStatus(
    string Provider,
    string Database,
    int AppliedMigrations,
    IReadOnlyList<string> PendingMigrations,
    IReadOnlyList<string> InstalledGuards,
    IReadOnlyList<string> MissingGuards,
    long Documents,
    long JournalEntries)
{
    public bool IsHealthy => PendingMigrations.Count == 0 && MissingGuards.Count == 0;
}

/// <summary>
/// نقطة إقلاع واحدة للتطبيق: تتحقق من الاتصال، تطبّق الـMigrations، ثم تتحقق أن الحمايات مركّبة.
/// كل فشل يخرج كـ<see cref="DatabaseStartupException"/> مصنّف، فلا يصل استثناء خام إلى الواجهة.
/// </summary>
public static class DatabaseBootstrapper
{
    public static async Task<DatabaseStatus> InitializeAsync(BunyanDbContext db, CancellationToken ct = default)
    {
        if (!db.Database.GetMigrations().Any())
            throw new DatabaseStartupException(DatabaseFailure.Verification,
                "لا توجد Migrations في المشروع.",
                "تأكد أن مشروعي Bunyan.Migrations.Sqlite و Bunyan.Migrations.Postgres موجودان ومُشار إليهما من التطبيق.");

        try
        {
            // فتح الاتصال ينشئ ملف SQLite لو لم يكن موجودًا، ويفشل فورًا لو الخادم غير متاح.
            await db.Database.OpenConnectionAsync(ct);
            await db.Database.CloseConnectionAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new DatabaseStartupException(DatabaseFailure.Connection,
                "تعذّر الاتصال بقاعدة البيانات.",
                await DescribeConnectionAsync(db, ct), exception);
        }

        try
        {
            await db.Database.MigrateAsync(ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new DatabaseStartupException(DatabaseFailure.Migration,
                "فشل تطبيق ترقية قاعدة البيانات (Migrations).",
                exception.Message, exception);
        }

        var status = await VerifyAsync(db, ct);
        if (!status.IsHealthy)
            throw new DatabaseStartupException(DatabaseFailure.Verification,
                "قاعدة البيانات غير مطابقة للمخطط المطلوب.",
                DescribeProblems(status));

        return status;
    }

    /// <summary>فحص بدون تعديل: الـMigrations المطبّقة والمعلّقة، والحمايات المركّبة والناقصة، وعدد الصفوف.</summary>
    public static async Task<DatabaseStatus> VerifyAsync(BunyanDbContext db, CancellationToken ct = default)
    {
        var provider = db.Database.ProviderName ?? "";
        var isSqlite = provider.Contains("Sqlite", StringComparison.Ordinal);

        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();
        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();

        IReadOnlyList<string> installed = [];
        try
        {
            installed = await InstalledGuardsAsync(db, isSqlite, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // جداول الحماية غير موجودة بعد: تُعرض كناقصة، لا كتعطّل.
        }

        var expected = ExpectedGuards(isSqlite);
        var missing = expected.Except(installed, StringComparer.Ordinal).Order().ToList();

        var (documents, entries) = (0L, 0L);
        if (pending.Count == 0)
        {
            try
            {
                documents = await db.Documents.LongCountAsync(ct);
                entries = await db.JournalEntries.LongCountAsync(ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // القاعدة بلا جداول بعد.
            }
        }

        return new DatabaseStatus(
            isSqlite ? "SQLite" : "PostgreSQL",
            await DescribeDatabaseAsync(db),
            applied.Count,
            pending,
            installed.Order().ToList(),
            missing,
            documents,
            entries);
    }

    public static IReadOnlyList<string> ExpectedGuards(bool isSqlite) =>
        isSqlite
            ? DatabaseGuards.Guards.Select(g => g.Name).ToList()
            : DatabaseGuards.Guards.Concat(DatabaseGuards.PostgresOnlyGuards).Select(g => g.Name).ToList();

    private static async Task<IReadOnlyList<string>> InstalledGuardsAsync(
        BunyanDbContext db, bool isSqlite, CancellationToken ct)
    {
        var sql = isSqlite
            ? "SELECT name AS \"Value\" FROM sqlite_master WHERE type = 'trigger'"
            : "SELECT tgname AS \"Value\" FROM pg_trigger WHERE NOT tgisinternal";

        return await db.Database.SqlQueryRaw<string>(sql).ToListAsync(ct);
    }

    private static async Task<string> DescribeConnectionAsync(BunyanDbContext db, CancellationToken ct)
    {
        try
        {
            var connection = db.Database.GetDbConnection();
            return $"المزود: {db.Database.ProviderName}. القاعدة: {connection.Database}. الخادم: {connection.DataSource}.";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return exception.Message;
        }
    }

    private static Task<string> DescribeDatabaseAsync(BunyanDbContext db)
    {
        try
        {
            var connection = db.Database.GetDbConnection();
            var name = string.IsNullOrWhiteSpace(connection.Database) ? connection.DataSource : connection.Database;
            return Task.FromResult(string.IsNullOrWhiteSpace(name) ? "(غير معروف)" : name);
        }
        catch (Exception)
        {
            return Task.FromResult("(غير معروف)");
        }
    }

    private static string DescribeProblems(DatabaseStatus status)
    {
        var parts = new List<string>();
        if (status.PendingMigrations.Count > 0)
            parts.Add($"Migrations معلّقة: {string.Join(", ", status.PendingMigrations)}");
        if (status.MissingGuards.Count > 0)
            parts.Add($"حمايات ناقصة: {string.Join(", ", status.MissingGuards)}");
        return string.Join(" | ", parts);
    }
}
