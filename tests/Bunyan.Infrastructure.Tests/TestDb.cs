using Bunyan.Application;
using Bunyan.Domain;
using Bunyan.Infrastructure;
using Bunyan.Migrations.Postgres;
using Bunyan.Migrations.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>قاعدة جديدة لكل اختبار. المزود يحدده BUNYAN_TEST_PROVIDER.</summary>
public sealed class TestDb : IAsyncDisposable
{
    public static bool UsePostgres => Environment.GetEnvironmentVariable("BUNYAN_TEST_PROVIDER") == "postgres";

    private DbContextOptions<BunyanDbContext> _options = null!;
    public string SqlitePath { get; } = Path.Combine(Path.GetTempPath(), $"bunyan-{Guid.NewGuid():N}.db");

    public Guid CompanyA { get; private set; }
    public Guid CompanyB { get; private set; }
    public Guid CashA { get; private set; }
    public Guid RevenueA { get; private set; }
    public Guid ProjectB { get; private set; }

    public BunyanDbContext NewContext() => new(_options);

    public static async Task<TestDb> CreateAsync()
    {
        var t = new TestDb();
        if (UsePostgres)
        {
            var server = Environment.GetEnvironmentVariable("BUNYAN_POSTGRES")!;
            t._options = PostgresDatabase.Options($"{server};Database=t_{Guid.NewGuid():N}");
        }
        else
        {
            t._options = SqliteDatabase.Options($"Data Source={t.SqlitePath};Foreign Keys=True");
        }

        await using var db = t.NewContext();
        await db.Database.EnsureCreatedAsync();
        await DatabaseGuards.InstallAsync(db);
        await t.SeedAsync(db);
        return t;
    }

    private async Task SeedAsync(BunyanDbContext db)
    {
        var a = new Company { Name = "A", CountryCode = "EG", CurrencyCode = "EGP" };
        var b = new Company { Name = "B", CountryCode = "KW", CurrencyCode = "KWD" };
        var cash = new Account { CompanyId = a.Id, Code = "1110", Name = "Cash" };
        var revenue = new Account { CompanyId = a.Id, Code = "4100", Name = "Revenue" };
        var projectB = new Project { CompanyId = b.Id, Code = "P1", Name = "B project" };
        db.AddRange(
            new Currency { Code = "EGP", MinorUnits = 2 },
            new Currency { Code = "KWD", MinorUnits = 3 },
            a, b, cash, revenue, projectB);
        await db.SaveChangesAsync();
        (CompanyA, CompanyB, CashA, RevenueA, ProjectB) = (a.Id, b.Id, cash.Id, revenue.Id, projectB.Id);
    }

    public PostingRequest Request(long amount = 10_000, Guid? operationId = null, Guid? projectId = null,
        Guid? creditAccount = null) => new(
        CompanyA, "REC", new DateTime(2027, 1, 1, 10, 30, 0, DateTimeKind.Utc),
        operationId ?? Guid.CreateVersion7(), projectId,
        [
            new JournalLine { AccountId = CashA, Debit = amount },
            new JournalLine { AccountId = creditAccount ?? RevenueA, Credit = amount },
        ]);

    public async Task<Document> PostAsync(PostingRequest request)
    {
        await using var db = NewContext();
        return await new PostingService(db).PostAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        if (UsePostgres)
        {
            await using var db = NewContext();
            await db.Database.EnsureDeletedAsync();
            return;
        }

        SqliteConnection.ClearAllPools();
        File.Delete(SqlitePath);
    }
}
