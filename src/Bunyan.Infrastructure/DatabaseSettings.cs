using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

public enum DatabaseProvider { Sqlite, Postgres }

/// <summary>إعدادات الاتصال كما تُقرأ من appsettings.json أو من متغيّرات البيئة.</summary>
public sealed record DatabaseSettings(DatabaseProvider Provider, string ConnectionString)
{
    /// <summary>
    /// وصف آمن للسجل: المضيف والقاعدة فقط، بلا مستخدم ولا كلمة مرور.
    /// يُستخدم عند الحاجة إلى طباعة أي شيء عن الاتصال.
    /// </summary>
    public string Describe()
    {
        if (Provider == DatabaseProvider.Sqlite)
        {
            try
            {
                return new SqliteConnectionStringBuilder(ConnectionString).DataSource;
            }
            catch (ArgumentException)
            {
                return "SQLite";
            }
        }

        try
        {
            var builder = new Npgsql.NpgsqlConnectionStringBuilder(ConnectionString);
            return $"{builder.Host}:{builder.Port}/{builder.Database}";
        }
        catch (ArgumentException)
        {
            return "Postgres";
        }
    }

    /// <summary>
    /// طباعة الكائن بالخطأ لا تكشف نص الاتصال: تُطبع صفة الوصف الآمنة لا غير.
    /// </summary>
    public override string ToString() => $"{Provider} ({Describe()})";

    public const string ProviderKey = "Database:Provider";
    public const string ConnectionKey = "Database:ConnectionString";
    public const string ProviderEnvironmentVariable = "BUNYAN_PROVIDER";
    public const string ConnectionEnvironmentVariable = "BUNYAN_CONNECTION";

    /// <summary>
    /// يقرأ الإعدادات من قيم نصية. يرمي <see cref="DatabaseStartupException"/> بنوع
    /// <see cref="DatabaseFailure.Configuration"/> لو القيم ناقصة أو غير معروفة.
    /// </summary>
    public static DatabaseSettings FromValues(string? provider, string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(provider))
            throw new DatabaseStartupException(DatabaseFailure.Configuration,
                "لم يُحدَّد مزود قاعدة البيانات.",
                $"المفتاح {ProviderKey} مطلوب، وقيمه المقبولة: Sqlite أو Postgres.");

        if (!Enum.TryParse<DatabaseProvider>(provider.Trim(), ignoreCase: true, out var parsed))
            throw new DatabaseStartupException(DatabaseFailure.Configuration,
                "مزود قاعدة البيانات غير معروف.",
                $"القيمة المقروءة: «{provider}». المقبول: Sqlite أو Postgres.");

        if (string.IsNullOrWhiteSpace(connectionString))
            throw new DatabaseStartupException(DatabaseFailure.Configuration,
                "لم يُحدَّد نص الاتصال بقاعدة البيانات.",
                $"المفتاح {ConnectionKey} مطلوب.");

        return new DatabaseSettings(parsed, connectionString.Trim());
    }

    /// <summary>الإعدادات من ملف التكوين، مع السماح لمتغيّرات البيئة بالتجاوز.</summary>
    public static DatabaseSettings FromConfiguration(
        string? provider, string? connectionString, Func<string, string?> environment)
    {
        var fromEnvironmentProvider = environment(ProviderEnvironmentVariable);
        var fromEnvironmentConnection = environment(ConnectionEnvironmentVariable);

        return FromValues(
            string.IsNullOrWhiteSpace(fromEnvironmentProvider) ? provider : fromEnvironmentProvider,
            string.IsNullOrWhiteSpace(fromEnvironmentConnection) ? connectionString : fromEnvironmentConnection);
    }
}

public static class DatabaseSettingsExtensions
{
    /// <summary>
    /// مسار SQLite النسبي يُثبَّت على مجلد التطبيق، فلا يعتمد على مجلد التشغيل الحالي
    /// (وإلا انتهت القاعدة في مكان غير متوقع عند التشغيل من Visual Studio أو من اختصار).
    /// </summary>
    public static DatabaseSettings ResolveRelativeSqlitePath(this DatabaseSettings settings, string baseDirectory)
    {
        if (settings.Provider != DatabaseProvider.Sqlite || string.IsNullOrWhiteSpace(baseDirectory))
            return settings;

        var builder = new SqliteConnectionStringBuilder(settings.ConnectionString);
        var path = builder.DataSource;

        if (string.IsNullOrWhiteSpace(path) || path == ":memory:" || Path.IsPathRooted(path))
            return settings;

        builder.DataSource = Path.Combine(baseDirectory, path);
        return settings with { ConnectionString = builder.ConnectionString };
    }
}

/// <summary>يبني خيارات <see cref="BunyanDbContext"/> للمزود المطلوب مع مجمّع الـMigrations الصحيح.</summary>
public static class BunyanDatabase
{
    public const string SqliteMigrationsAssembly = "Bunyan.Migrations.Sqlite";
    public const string PostgresMigrationsAssembly = "Bunyan.Migrations.Postgres";

    public static DbContextOptions<BunyanDbContext> Options(DatabaseSettings settings) =>
        settings.Provider switch
        {
            DatabaseProvider.Sqlite => new DbContextOptionsBuilder<BunyanDbContext>()
                .UseSqlite(settings.ConnectionString, o => o.MigrationsAssembly(SqliteMigrationsAssembly))
                .Options,
            DatabaseProvider.Postgres => new DbContextOptionsBuilder<BunyanDbContext>()
                .UseNpgsql(settings.ConnectionString, o => o.MigrationsAssembly(PostgresMigrationsAssembly))
                .Options,
            _ => throw new DatabaseStartupException(DatabaseFailure.Configuration,
                "مزود قاعدة البيانات غير مدعوم.", settings.Provider.ToString()),
        };
}
