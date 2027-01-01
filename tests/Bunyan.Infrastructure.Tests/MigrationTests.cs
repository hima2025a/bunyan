using Bunyan.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// الـMigrations وحدها تبني قاعدة كاملة ومحمية: بلا DatabaseInitializer وبلا أي خطوة يدوية.
/// </summary>
public sealed class MigrationTests
{
    [Fact]
    public async Task Migrations_alone_build_a_guarded_database()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        // القاعدة بُنيت بـMigrateAsync فقط داخل TestDb، والـTriggers جاءت من الـMigration.
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());

        var installed = await InstalledTriggersAsync(db);
        Assert.Equal(ExpectedGuards(db).Order(), installed.Order());
    }

    /// <summary>كل حماية موجودة في المزودين، وبنفس الأسماء، ونفسها المركّبة في القاعدة.</summary>
    [Fact]
    public async Task Both_engines_install_the_same_guards()
    {
        var expected = DatabaseGuards.Guards.Select(g => g.Name).Order().ToArray();

        var sqlite = DatabaseGuards.Sqlite.Concat(DatabaseGuards.Phase1Sqlite)
            .Where(s => s.Contains("CREATE TRIGGER", StringComparison.Ordinal))
            .Select(s => s.Split("CREATE TRIGGER ", StringSplitOptions.None)[1].Split(' ')[0])
            .Order().ToArray();
        var postgres = DatabaseGuards.Postgres.Concat(DatabaseGuards.Phase1Postgres)
            .Where(s => s.Contains("CREATE OR REPLACE TRIGGER", StringComparison.Ordinal))
            .Select(s => s.Split("CREATE OR REPLACE TRIGGER ", StringSplitOptions.None)[1].Split(' ')[0])
            .Order().ToArray();

        Assert.Equal(expected, sqlite);
        Assert.Equal(expected.Concat(DatabaseGuards.PostgresOnlyGuards.Select(g => g.Name)).Order().ToArray(),
            postgres);

        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        Assert.Equal(ExpectedGuards(db).Order().ToArray(), (await InstalledTriggersAsync(db)).Order().ToArray());
    }

    /// <summary>الجدولان يحملان نفس الأعمدة والعلاقات الأساسية على المزودين.</summary>
    [Fact]
    public async Task Model_relations_and_indexes_are_identical_on_both_providers()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var fks = db.Model.GetEntityTypes()
            .SelectMany(e => e.GetForeignKeys().Select(f => $"{e.ClrType.Name}->{f.PrincipalEntityType.ClrType.Name}"))
            .Order().ToArray();
        var indexes = db.Model.GetEntityTypes()
            .SelectMany(e => e.GetIndexes().Select(i => $"{e.ClrType.Name}({string.Join(',', i.Properties.Select(p => p.Name))})"))
            .Order().ToArray();

        Assert.Contains("Document->Project", fks);
        Assert.Contains("JournalEntry->Document", fks);
        Assert.Contains("JournalEntry->JournalEntry", fks);
        Assert.Contains("JournalLine->Account", fks);
        Assert.Contains("JournalLine->Project", fks);
        Assert.Contains("JournalLine->JournalEntry", fks);

        Assert.Contains("Document(CompanyId,OperationId)", indexes);
        Assert.Contains("Document(CompanyId,DocType,Year,Number)", indexes);
        Assert.Contains("JournalEntry(CompanyId,DocumentId,EntryPurpose)", indexes);
        Assert.Contains("JournalEntry(CompanyId,ReversesEntryId)", indexes);

        Assert.All(db.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()),
            fk => Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior));
    }

    private static IEnumerable<string> ExpectedGuards(BunyanDbContext db) =>
        db.Database.ProviderName!.Contains("Sqlite", StringComparison.Ordinal)
            ? DatabaseGuards.Guards.Select(g => g.Name)
            : DatabaseGuards.Guards.Concat(DatabaseGuards.PostgresOnlyGuards).Select(g => g.Name);

    private static async Task<List<string>> InstalledTriggersAsync(BunyanDbContext db)
    {
        var sql = db.Database.ProviderName!.Contains("Sqlite", StringComparison.Ordinal)
            ? "SELECT name AS \"Value\" FROM sqlite_master WHERE type = 'trigger'"
            : "SELECT tgname AS \"Value\" FROM pg_trigger WHERE NOT tgisinternal";

        return await db.Database.SqlQueryRaw<string>(sql).ToListAsync();
    }
}
