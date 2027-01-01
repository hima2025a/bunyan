using System.Data.Common;
using Bunyan.Domain;
using Bunyan.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

public sealed class CompatibilityTests
{
    [Fact]
    public async Task Unbalanced_entry_is_rejected_and_nothing_is_saved()
    {
        await using var t = await TestDb.CreateAsync();
        var bad = t.Request() with
        {
            Lines = [new JournalLine { AccountId = t.CashA, Debit = 100 },
                     new JournalLine { AccountId = t.RevenueA, Credit = 99 }],
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => t.PostAsync(bad));

        await using var db = t.NewContext();
        Assert.Equal(0, await db.Documents.CountAsync());
    }

    [Fact]
    public async Task Failure_in_the_middle_rolls_back_document_and_number()
    {
        await using var t = await TestDb.CreateAsync();

        await Assert.ThrowsAsync<DbUpdateException>(
            () => t.PostAsync(t.Request(creditAccount: Guid.CreateVersion7())));

        await using (var db = t.NewContext())
        {
            Assert.Equal(0, await db.Documents.CountAsync());
            Assert.Equal(0, await db.JournalEntries.CountAsync());
        }
        Assert.Equal(1, (await t.PostAsync(t.Request())).Number);
    }

    [Fact]
    public async Task Twenty_parallel_postings_get_distinct_numbers()
    {
        await using var t = await TestDb.CreateAsync();

        var documents = await Task.WhenAll(
            Enumerable.Range(0, 20).Select(_ => Task.Run(() => t.PostAsync(t.Request()))));

        Assert.Equal(Enumerable.Range(1, 20).Select(i => (long)i),
            documents.Select(d => d.Number).Order());
    }

    [Fact]
    public async Task Same_operation_is_saved_once()
    {
        await using var t = await TestDb.CreateAsync();
        var operation = Guid.CreateVersion7();
        await t.PostAsync(t.Request(operationId: operation));

        await Assert.ThrowsAsync<DbUpdateException>(() => t.PostAsync(t.Request(operationId: operation)));

        await using var db = t.NewContext();
        Assert.Equal(1, await db.Documents.CountAsync());
    }

    [Fact]
    public async Task Second_entry_for_the_same_source_is_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());

        await using var db = t.NewContext();
        db.JournalEntries.Add(new JournalEntry { CompanyId = t.CompanyA, DocumentId = document.Id });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Cannot_link_a_record_of_another_company()
    {
        await using var t = await TestDb.CreateAsync();

        await Assert.ThrowsAsync<DbUpdateException>(() => t.PostAsync(t.Request(projectId: t.ProjectB)));
    }

    [Fact]
    public async Task Posted_records_cannot_be_deleted_or_changed_even_by_sql()
    {
        await using var t = await TestDb.CreateAsync();
        await t.PostAsync(t.Request());
        await using var db = t.NewContext();

        await Assert.ThrowsAnyAsync<DbException>(() => db.JournalLines.ExecuteDeleteAsync());
        await Assert.ThrowsAnyAsync<DbException>(() => db.Documents.ExecuteDeleteAsync());
        await Assert.ThrowsAnyAsync<DbException>(() => db.Documents.ExecuteUpdateAsync(
            s => s.SetProperty(d => d.Number, 999L)));
        Assert.Equal(2, await db.JournalLines.CountAsync());
    }

    [Fact]
    public async Task No_relationship_cascades_on_delete()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var keys = db.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()).ToList();

        Assert.NotEmpty(keys);
        Assert.All(keys, k => Assert.Equal(DeleteBehavior.Restrict, k.DeleteBehavior));
    }

    [Fact]
    public async Task Stale_version_is_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        await using var first = t.NewContext();
        await using var second = t.NewContext();
        var one = await first.Projects.SingleAsync(p => p.Id == t.ProjectB);
        var two = await second.Projects.SingleAsync(p => p.Id == t.ProjectB);

        one.Name = "first";
        await first.SaveChangesAsync();
        two.Name = "second";

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public async Task Large_money_guid_and_utc_round_trip()
    {
        await using var t = await TestDb.CreateAsync();
        var request = t.Request(amount: 900_000_000_000_000L);
        var saved = await t.PostAsync(request);

        await using var db = t.NewContext();
        var document = await db.Documents.SingleAsync();
        Assert.Equal(saved.Id, document.Id);
        Assert.Equal(request.DocDateUtc, document.DocDateUtc);
        Assert.Equal(DateTimeKind.Utc, document.DocDateUtc.Kind);
        Assert.Equal(900_000_000_000_000L, await db.JournalLines.SumAsync(l => l.Debit));
        Assert.Equal(3, (await db.Currencies.SingleAsync(c => c.Code == "KWD")).MinorUnits);
    }

    [Fact]
    public async Task Sqlite_online_backup_can_be_opened()
    {
        if (TestDb.UsePostgres) return; // PostgreSQL يُختبر بـ pg_dump في الـworkflow.

        await using var t = await TestDb.CreateAsync();
        await t.PostAsync(t.Request());
        var copy = t.SqlitePath + ".bak";
        await using (var source = new SqliteConnection($"Data Source={t.SqlitePath}"))
        await using (var target = new SqliteConnection($"Data Source={copy}"))
        {
            await source.OpenAsync();
            await target.OpenAsync();
            source.BackupDatabase(target);

            await using var check = target.CreateCommand();
            check.CommandText = "PRAGMA integrity_check";
            Assert.Equal("ok", (string?)await check.ExecuteScalarAsync());
            check.CommandText = "SELECT COUNT(*) FROM \"JournalLines\"";
            Assert.Equal(2L, (long)(await check.ExecuteScalarAsync())!);
        }
        SqliteConnection.ClearAllPools();
        File.Delete(copy);
    }
}
