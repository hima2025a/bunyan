using Microsoft.Extensions.Configuration;
using Bunyan.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>إقلاع التطبيق: الإعدادات، بناء الخيارات، الاتصال، الـMigrations، وتحقّق الحمايات.</summary>
public sealed class DatabaseStartupTests
{
    private static string TempPath(string suffix = ".db") =>
        Path.Combine(Path.GetTempPath(), $"bunyan-start-{Guid.NewGuid():N}{suffix}");

    [Fact]
    public void Missing_connection_string_is_a_configuration_failure()
    {
        var failure = Assert.Throws<DatabaseStartupException>(
            () => DatabaseSettings.FromValues("Sqlite", "  "));

        Assert.Equal(DatabaseFailure.Configuration, failure.Failure);
    }

    [Fact]
    public void Unknown_provider_is_a_configuration_failure()
    {
        var failure = Assert.Throws<DatabaseStartupException>(
            () => DatabaseSettings.FromValues("Oracle", "Data Source=x"));

        Assert.Equal(DatabaseFailure.Configuration, failure.Failure);
    }

    [Fact]
    public void Environment_overrides_the_configuration_file()
    {
        var settings = DatabaseSettings.FromConfiguration(
            "Sqlite", "Data Source=from-file.db",
            name => name == DatabaseSettings.ConnectionEnvironmentVariable ? "Data Source=from-env.db" : null);

        Assert.Equal(DatabaseProvider.Sqlite, settings.Provider);
        Assert.Equal("Data Source=from-env.db", settings.ConnectionString);
    }

    [Fact]
    public void Relative_sqlite_path_is_resolved_against_the_application_directory()
    {
        var settings = DatabaseSettings.FromValues("Sqlite", "Data Source=bunyan.db")
            .ResolveRelativeSqlitePath("/apps/bunyan");

        var builder = new SqliteConnectionStringBuilder(settings.ConnectionString);
        Assert.Equal(Path.Combine("/apps/bunyan", "bunyan.db"), builder.DataSource);
    }

    [Fact]
    public void Absolute_and_in_memory_paths_are_left_alone()
    {
        var absolute = DatabaseSettings.FromValues("Sqlite", "Data Source=/var/lib/bunyan.db")
            .ResolveRelativeSqlitePath("/apps/bunyan");
        var memory = DatabaseSettings.FromValues("Sqlite", "Data Source=:memory:")
            .ResolveRelativeSqlitePath("/apps/bunyan");

        Assert.Equal("Data Source=/var/lib/bunyan.db", absolute.ConnectionString);
        Assert.Equal("Data Source=:memory:", memory.ConnectionString);
    }

    /// <summary>الخيارات المبنية من الإعدادات تجد مجمّع الـMigrations الصحيح لكل مزود.</summary>
    [Fact]
    public void Both_providers_resolve_their_migrations_assembly()
    {
        var sqlite = new BunyanDbContext(BunyanDatabase.Options(
            DatabaseSettings.FromValues("Sqlite", "Data Source=:memory:")));
        var postgres = new BunyanDbContext(BunyanDatabase.Options(
            DatabaseSettings.FromValues("Postgres", "Host=127.0.0.1;Database=x;Username=postgres")));

        var sqliteMigrations = sqlite.Database.GetMigrations().ToList();
        var postgresMigrations = postgres.Database.GetMigrations().ToList();

        // العدد يتغيّر مع كل مرحلة، فالمهم أن كل مزود قرأ مجمّعه هو لا مجمّع الآخر.
        Assert.NotEmpty(sqliteMigrations);
        Assert.Equal(sqliteMigrations.Count, postgresMigrations.Count);
        Assert.Contains(sqliteMigrations, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
        Assert.Contains(postgresMigrations, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
        // كل مزود قرأ مجمّعه: معرّفات الـMigration تحمل طوابع زمنية مختلفة (23446 مقابل 23450).
        Assert.NotEqual(sqliteMigrations[0], postgresMigrations[0]);
    }

    [Fact]
    public async Task Healthy_new_database_reports_migrations_and_guards()
    {
        var path = TempPath();
        try
        {
            await using var db = new BunyanDbContext(BunyanDatabase.Options(
                DatabaseSettings.FromValues("Sqlite", $"Data Source={path};Foreign Keys=True")));

            var status = await DatabaseBootstrapper.InitializeAsync(db);

            Assert.True(status.IsHealthy);
            Assert.Equal("SQLite", status.Provider);
            Assert.Equal(db.Database.GetMigrations().Count(), status.AppliedMigrations);
            Assert.Empty(status.PendingMigrations);
            Assert.Empty(status.MissingGuards);
            Assert.Equal(DatabaseGuards.Guards.Length, status.InstalledGuards.Count);
            Assert.Equal(0, status.Documents);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Unreachable_server_is_a_connection_failure()
    {
        await using var db = new BunyanDbContext(BunyanDatabase.Options(DatabaseSettings.FromValues(
            "Postgres", "Host=127.0.0.1;Port=1;Database=x;Username=postgres;Timeout=3;Command Timeout=3")));

        var failure = await Assert.ThrowsAsync<DatabaseStartupException>(
            () => DatabaseBootstrapper.InitializeAsync(db));

        Assert.Equal(DatabaseFailure.Connection, failure.Failure);
    }

    [Fact]
    public async Task Unwritable_sqlite_location_is_a_connection_failure()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bunyan-missing-{Guid.NewGuid():N}", "bunyan.db");
        await using var db = new BunyanDbContext(BunyanDatabase.Options(
            DatabaseSettings.FromValues("Sqlite", $"Data Source={path}")));

        var failure = await Assert.ThrowsAsync<DatabaseStartupException>(
            () => DatabaseBootstrapper.InitializeAsync(db));

        Assert.Equal(DatabaseFailure.Connection, failure.Failure);
    }

    [Fact]
    public async Task Conflicting_schema_is_a_migration_failure()
    {
        var path = TempPath();
        try
        {
            await using (var connection = new SqliteConnection($"Data Source={path}"))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE \"Documents\" (\"Something\" TEXT)";
                await command.ExecuteNonQueryAsync();
            }

            await using var db = new BunyanDbContext(BunyanDatabase.Options(
                DatabaseSettings.FromValues("Sqlite", $"Data Source={path}")));

            var failure = await Assert.ThrowsAsync<DatabaseStartupException>(
                () => DatabaseBootstrapper.InitializeAsync(db));

            Assert.Equal(DatabaseFailure.Migration, failure.Failure);
            Assert.NotNull(failure.InnerException);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    /// <summary>حماية محذوفة تُكتشف قبل فتح الشاشة، لا بعد أن تتلف البيانات.</summary>
    [Fact]
    public async Task Missing_guard_is_reported_as_unhealthy()
    {
        var path = TempPath();
        try
        {
            var options = BunyanDatabase.Options(
                DatabaseSettings.FromValues("Sqlite", $"Data Source={path}"));
            await using var db = new BunyanDbContext(options);
            await DatabaseBootstrapper.InitializeAsync(db);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER \"trg_line_update\"");

            var status = await DatabaseBootstrapper.VerifyAsync(db);

            Assert.False(status.IsHealthy);
            Assert.Contains("trg_line_update", status.MissingGuards);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Startup_fails_when_a_guard_is_missing()
    {
        var path = TempPath();
        try
        {
            var options = BunyanDatabase.Options(
                DatabaseSettings.FromValues("Sqlite", $"Data Source={path}"));
            await using var db = new BunyanDbContext(options);
            await DatabaseBootstrapper.InitializeAsync(db);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER \"trg_doc_delete\"");

            var failure = await Assert.ThrowsAsync<DatabaseStartupException>(
                () => DatabaseBootstrapper.InitializeAsync(db));

            Assert.Equal(DatabaseFailure.Verification, failure.Failure);
            Assert.Contains("trg_doc_delete", failure.Detail);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}

/// <summary>إعدادات التطبيق المرفقة يجب أن تكون صالحة، وإلا فشل الإقلاع عند أول تشغيل.</summary>
public sealed class ApplicationSettingsTests
{
    [Fact]
    public void Shipped_appsettings_is_a_valid_database_configuration()
    {
        var file = FindAppSettings();
        Assert.NotNull(file);

        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .SetBasePath(Path.GetDirectoryName(file)!)
            .AddJsonFile(Path.GetFileName(file)!, optional: false)
            .Build();

        var settings = DatabaseSettings.FromConfiguration(
            configuration[DatabaseSettings.ProviderKey],
            configuration[DatabaseSettings.ConnectionKey],
            _ => null);

        Assert.Equal(DatabaseProvider.Sqlite, settings.Provider);
        Assert.False(string.IsNullOrWhiteSpace(settings.ConnectionString));
    }

    private static string? FindAppSettings()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "Bunyan.Desktop", "appsettings.json");
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }

        return null;
    }
}
