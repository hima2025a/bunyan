using System.Data.Common;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>هجوم مباشر بـ SQL، دون المرور بالخدمات.</summary>
public sealed class SqlGuardTests
{
    private static Task Rejected(BunyanDbContext db, string sql, params object[] args) =>
        Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync(sql, args));

    [Fact]
    public async Task Every_document_column_is_immutable()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());
        await using var db = t.NewContext();

        foreach (var property in db.Model.FindEntityType(typeof(Document))!.GetProperties())
        {
            var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            object value =
                type == typeof(Guid) ? Guid.CreateVersion7() :
                type == typeof(string) ? "tampered" :
                type == typeof(int) ? 2030 :
                type == typeof(long) ? 999L :
                type == typeof(DateOnly) ? new DateOnly(2027, 1, 9) :
                type == typeof(DateTime) ? new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc) :
                type == typeof(DocumentStatus) ? 0 :
                throw new InvalidOperationException($"نوع غير مغطى: {property.Name}");

            await Rejected(db, $"UPDATE \"Documents\" SET \"{property.Name}\" = {{0}} WHERE \"Id\" = {{1}}",
                value, document.Id);
        }
    }

    [Fact]
    public async Task Posted_rows_cannot_be_updated_or_deleted()
    {
        await using var t = await TestDb.CreateAsync();
        await t.PostAsync(t.Request());
        await using var db = t.NewContext();

        string[] statements =
        [
            "DELETE FROM \"JournalLines\"",
            "DELETE FROM \"JournalEntries\"",
            "DELETE FROM \"Documents\"",
            "DELETE FROM \"Accounts\"",
            "UPDATE \"JournalLines\" SET \"Debit\" = \"Debit\" + 1 WHERE \"Debit\" > 0",
            "UPDATE \"JournalEntries\" SET \"EntryPurpose\" = 'x'",
        ];
        foreach (var sql in statements)
            await Rejected(db, sql);

        Assert.Equal(2, await db.JournalLines.CountAsync());
    }

    [Fact]
    public async Task Cannot_add_lines_to_a_sealed_entry()
    {
        await using var t = await TestDb.CreateAsync();
        await t.PostAsync(t.Request());
        await using var db = t.NewContext();
        var entry = await db.JournalEntries.SingleAsync();

        db.JournalLines.Add(new JournalLine
            { CompanyId = t.CompanyA, EntryId = entry.Id, AccountId = t.CashA, Debit = 1 });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Cannot_mark_cancelled_without_a_reversal()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());
        await using var db = t.NewContext();

        await Rejected(db,
            "UPDATE \"Documents\" SET \"Status\" = 2, \"CancelReason\" = 'x', \"CancelledAtUtc\" = {0} WHERE \"Id\" = {1}",
            DateTime.UtcNow, document.Id);
    }

    [Fact]
    public async Task Drafts_can_be_deleted()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var draft = new Document
        {
            CompanyId = t.CompanyA, DocType = "REC", Year = 2027, Number = 99,
            DocDate = new DateOnly(2027, 1, 5), CreatedAtUtc = DateTime.UtcNow,
            OperationId = Guid.CreateVersion7(),
        };
        db.Documents.Add(draft);
        await db.SaveChangesAsync();

        db.Documents.Remove(draft);

        Assert.Equal(1, await db.SaveChangesAsync());
    }

    [Fact]
    public async Task Provider_specific_bypasses_are_blocked()
    {
        await using var t = await TestDb.CreateAsync();
        await t.PostAsync(t.Request());
        await using var db = t.NewContext();

        if (TestDb.UsePostgres)
        {
            await Rejected(db, "TRUNCATE \"JournalLines\"");
        }
        else
        {
            await Rejected(db,
                "INSERT OR REPLACE INTO \"JournalLines\" SELECT * FROM \"JournalLines\" LIMIT 1");
        }
    }

    [Fact]
    public async Task Database_foreign_keys_restrict_delete()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var sql = TestDb.UsePostgres
            ? "SELECT delete_rule AS \"Value\" FROM information_schema.referential_constraints"
            : "SELECT f.\"on_delete\" AS \"Value\" FROM sqlite_master m, pragma_foreign_key_list(m.name) f WHERE m.type = 'table'";

        var rules = await db.Database.SqlQueryRaw<string>(sql).ToListAsync();

        Assert.NotEmpty(rules);
        Assert.All(rules, rule => Assert.Equal("RESTRICT", rule));
    }

    [Fact]
    public async Task Migrations_match_the_model()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }
}
