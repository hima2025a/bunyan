using Bunyan.Application;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// النسخ الاحتياطي والاستعادة: النسخة تُكتب في المجلد المعلن، وتُفحص، والاستعادة ترجع القاعدة
/// إلى حالة النسخة على قاعدة فيها بيانات فعلية — لا على قاعدة فارغة.
/// </summary>
public sealed class BackupTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"bunyan-backups-{Guid.NewGuid():N}");

    public BackupTests() => Environment.SetEnvironmentVariable("BUNYAN_BACKUP_FOLDER", _folder);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("BUNYAN_BACKUP_FOLDER", null);

        // ويندوز يرفض حذف ملف ما زال مقبضاً مفتوحاً عليه؛ نغلق مجمع اتصالات SQLite أولاً.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (!Directory.Exists(_folder))
            return;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(100);
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            }
        }
    }

    private static BackupService Service(TestDb t, BunyanDbContext db) =>
        new(db, t.Session, t.Authorizer, t.Audit(db));

    [Fact]
    public async Task Backup_lands_in_the_announced_folder_and_verifies()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await t.PostAsync(t.Request(25_000));
        var service = Service(t, db);

        if (TestDb.UsePostgres)
        {
            // نسخ PostgreSQL يحتاج pg_dump على الجهاز؛ إمّا ينجح أو يشرح السبب بوضوح.
            try
            {
                var created = await service.CreateAsync();
                Assert.True(File.Exists(created.FullPath));
            }
            catch (BunyanException failure)
            {
                Assert.Contains("pg_dump", failure.Message);
            }

            return;
        }

        var backup = await service.CreateAsync();

        Assert.True(File.Exists(backup.FullPath));
        Assert.Equal(Path.GetFullPath(_folder), Path.GetFullPath(service.Folder));
        Assert.Equal(service.Folder, Path.GetDirectoryName(backup.FullPath));

        var check = service.Verify(backup.FileName);
        Assert.True(check.Ok, check.Message);
        Assert.True(check.Documents >= 1);
        Assert.True(check.JournalEntries >= 1);

        Assert.Contains(service.List(), f => f.FileName == backup.FileName);
    }

    [Fact]
    public void Verifying_a_file_that_is_not_a_database_fails_clearly()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "bunyan-broken.db");
        File.WriteAllText(path, "this is not a database");

        var check = new BackupServiceProbe(_folder).Verify("bunyan-broken.db");

        Assert.False(check.Ok);
        Assert.Contains("SQLite", check.Message);
    }

    [Fact]
    public async Task Restore_brings_the_database_back_to_the_backup_state()
    {
        // الاستعادة داخل النظام مدعومة لمزوّد SQLite (جهاز المستخدم)؛ PostgreSQL بأدواته.
        if (TestDb.UsePostgres)
            return;

        await using var t = await TestDb.CreateAsync();

        await using (var db = t.NewContext())
            await t.PostAsync(t.Request(30_000));

        BackupFile backup;
        await using (var db = t.NewContext())
            backup = await Service(t, db).CreateAsync();

        // مستند ثانٍ بعد النسخة: يجب أن يختفي بالاستعادة.
        await using (var db = t.NewContext())
            await t.PostAsync(t.Request(40_000));

        int beforeRestore;
        await using (var db = t.NewContext())
            beforeRestore = await db.Documents.CountAsync();
        Assert.Equal(2, beforeRestore);

        await using (var db = t.NewContext())
        {
            var result = await Service(t, db).RestoreAsync(backup.FileName);
            Assert.True(result.Ok, result.Message);
            Assert.Contains("نسخة الأمان", result.Message);
        }

        await using (var db = t.NewContext())
        {
            Assert.Equal(1, await db.Documents.CountAsync());
            var document = await db.Documents.SingleAsync();
            Assert.Equal(30_000, await db.JournalLines.SumAsync(l => l.Debit));
        }

        Assert.Contains(Directory.EnumerateFiles(_folder), p => Path.GetFileName(p).StartsWith("bunyan-before-restore-"));
    }

    [Fact]
    public async Task Restore_refuses_a_damaged_backup_without_touching_data()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await t.PostAsync(t.Request(15_000));

        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "bunyan-damaged.db"), "garbage");

        var failure = await Assert.ThrowsAsync<BunyanException>(() => Service(t, db).RestoreAsync("bunyan-damaged.db"));
        Assert.Equal(BunyanError.InvalidRequest, failure.Error);
        Assert.Equal(1, await db.Documents.CountAsync());
    }

    /// <summary>فحص ملف بلا قاعدة بيانات: نفس منطق الخدمة على مجلد محدَّد.</summary>
    private sealed class BackupServiceProbe(string folder)
    {
        private readonly BackupService _service = new(
            new BunyanDbContext(new DbContextOptionsBuilder<BunyanDbContext>()
                .UseSqlite($"Data Source={Path.Combine(folder, "probe.db")}").Options),
            new UserSession(), new Authorizer(new UserSession()),
            new AuditLogService(new BunyanDbContext(new DbContextOptionsBuilder<BunyanDbContext>()
                .UseSqlite($"Data Source={Path.Combine(folder, "probe.db")}").Options), new UserSession(), new Authorizer(new UserSession())));

        public BackupVerification Verify(string fileName) => _service.Verify(fileName);
    }
}
