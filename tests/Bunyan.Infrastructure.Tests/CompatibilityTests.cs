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

        // مشروع شركة أخرى على سطر: يفشل بالمفتاح الأجنبي بعد حجز الرقم.
        var bad = t.Request() with
        {
            Lines = [new JournalLine { AccountId = t.CashA, Debit = 100, ProjectId = t.ProjectB },
                     new JournalLine { AccountId = t.RevenueA, Credit = 100 }],
        };
        await Assert.ThrowsAsync<DbUpdateException>(() => t.PostAsync(bad));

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
    public async Task Second_entry_for_the_same_source_is_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());

        await using var db = t.NewContext();
        db.JournalEntries.Add(new JournalEntry
            { CompanyId = t.CompanyA, DocumentId = document.Id, EntryDate = document.DocDate });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Cannot_link_a_record_of_another_company()
    {
        await using var t = await TestDb.CreateAsync();

        await Assert.ThrowsAsync<DbUpdateException>(() => t.PostAsync(t.Request(projectId: t.ProjectB)));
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
        Assert.Equal(request.DocDate, document.DocDate);
        Assert.Equal(DateTimeKind.Utc, document.CreatedAtUtc.Kind);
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

        // لا نترك أي مقبض مفتوح على الملف قبل النسخ: مجمع الاتصالات يبقي الملف مقفولاً
        // فيفشل BackupDatabase بـ "database is locked" بشكل متقطع.
        SqliteConnection.ClearAllPools();

        await using (var source = new SqliteConnection($"Data Source={t.SqlitePath};Pooling=False;Default Timeout=30"))
        await using (var target = new SqliteConnection($"Data Source={copy};Pooling=False;Default Timeout=30"))
        {
            await source.OpenAsync();
            await target.OpenAsync();
            await using (var busy = source.CreateCommand())
            {
                busy.CommandText = "PRAGMA busy_timeout = 30000";
                await busy.ExecuteNonQueryAsync();
            }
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
