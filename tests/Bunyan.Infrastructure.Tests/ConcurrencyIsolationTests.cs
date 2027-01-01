using System.Data.Common;
using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>التزامن وعزل الشركات: يُنفَّذ على SQLite وPostgreSQL بنفس الكود.</summary>
public sealed class ConcurrencyIsolationTests
{
    [Fact]
    public async Task Concurrent_postings_get_distinct_numbers()
    {
        await using var t = await TestDb.CreateAsync();

        var documents = await Task.WhenAll(
            Enumerable.Range(0, 12).Select(_ => Task.Run(() => t.PostAsync(t.Request()))));

        Assert.Equal(Enumerable.Range(1, 12).Select(i => (long)i), documents.Select(d => d.Number).Order());
        await using var db = t.NewContext();
        Assert.Equal(12, await db.Documents.CountAsync());
        Assert.Equal(24, await db.JournalLines.CountAsync());
    }

    /// <summary>نفس OperationId من عشر عمليات متزامنة: مستند واحد ونتيجة واحدة.</summary>
    [Fact]
    public async Task Concurrent_duplicate_operation_creates_one_document()
    {
        await using var t = await TestDb.CreateAsync();
        var request = t.Request(1_000);

        var results = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => Task.Run(() => t.PostAsync(request))));

        Assert.Single(results.Select(d => d.Id).Distinct());
        await using var db = t.NewContext();
        Assert.Equal(1, await db.Documents.CountAsync());
        Assert.Equal(1, await db.JournalEntries.CountAsync());
        Assert.Equal(2, await db.JournalLines.CountAsync());
    }

    /// <summary>بيانات شركة لا تظهر عند العمل باسم شركة أخرى.</summary>
    [Fact]
    public async Task Company_data_does_not_leak_into_another_company()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());

        await using var db = t.NewContext();
        Assert.Equal(0, await db.Documents.CountAsync(d => d.CompanyId == t.CompanyB));
        Assert.Equal(0, await db.JournalEntries.CountAsync(e => e.CompanyId == t.CompanyB));
        Assert.Equal(0, await db.JournalLines.CountAsync(l => l.CompanyId == t.CompanyB));

        var wrongCompany = await Assert.ThrowsAsync<BunyanException>(() => t.CancelAsync(document.Id, company: t.CompanyB));
        Assert.Equal(BunyanError.CompanyMismatch, wrongCompany.Error);

        // جلسة الشركة A لا تستطيع الترحيل باسم الشركة B: يُرفض قبل أي قراءة أو كتابة.
        var wrongCompanyPosting = t.Request() with { CompanyId = t.CompanyB };
        var rejected = await Assert.ThrowsAsync<BunyanException>(() => t.PostAsync(wrongCompanyPosting));
        Assert.Equal(BunyanError.CompanyMismatch, rejected.Error);
        Assert.Equal(0, await db.Documents.CountAsync(d => d.CompanyId == t.CompanyB));
    }

    /// <summary>المستند لا يرتبط بمشروع شركة أخرى، حتى بـSQL مباشر.</summary>
    [Fact]
    public async Task Document_cannot_link_to_another_company_project()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Documents" ("Id","CompanyId","Version","DocType","Year","Number","DocDate","CreatedAtUtc","Status","OperationId","RequestHash","ProjectId")
            VALUES ({0},{1},{2},'REC',2027,{3},{4},{5},1,{6},'x',{7})
            """,
            Guid.CreateVersion7(), t.CompanyA, 0L, 77L, new DateOnly(2027, 1, 5),
            DateTime.UtcNow, Guid.CreateVersion7(), t.ProjectB));
    }

    /// <summary>سطر لا يلتصق بقيد شركة أخرى، حتى بـSQL مباشر.</summary>
    [Fact]
    public async Task Line_cannot_attach_to_an_entry_of_another_company()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());

        await using var db = t.NewContext();
        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);

        await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "JournalLines" ("Id","CompanyId","Version","EntryId","AccountId","ProjectId","Debit","Credit")
            VALUES ({0},{1},{2},{3},{4},NULL,1,0)
            """, Guid.CreateVersion7(), t.CompanyB, 0L, entry.Id, t.CashA));
    }

    /// <summary>
    /// نفس الهجوم على SQLite مع تعطيل المفاتيح الأجنبية على الاتصال:
    /// الـTrigger وحده يمنع تسرّب الشركة.
    /// </summary>
    [Fact]
    public async Task Isolation_holds_on_sqlite_without_foreign_key_enforcement()
    {
        if (TestDb.UsePostgres) return;

        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());

        await using var db = t.NewSqliteContextWithoutForeignKeys();
        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);

        await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "JournalLines" ("Id","CompanyId","Version","EntryId","AccountId","ProjectId","Debit","Credit")
            VALUES ({0},{1},{2},{3},{4},NULL,1,0)
            """, Guid.CreateVersion7(), t.CompanyB, 0L, entry.Id, t.CashA));

        await Assert.ThrowsAnyAsync<DbException>(() => db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Documents" ("Id","CompanyId","Version","DocType","Year","Number","DocDate","CreatedAtUtc","Status","OperationId","RequestHash","ProjectId")
            VALUES ({0},{1},{2},'REC',2027,{3},{4},{5},1,{6},'x',{7})
            """,
            Guid.CreateVersion7(), t.CompanyA, 0L, 88L, new DateOnly(2027, 1, 5),
            DateTime.UtcNow, Guid.CreateVersion7(), t.ProjectB));
    }
}
