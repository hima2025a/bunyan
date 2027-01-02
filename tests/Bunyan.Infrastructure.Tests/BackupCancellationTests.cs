using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// إلغاء عملية نسخ أو استعادة: لا تبقى عملية خارجية تعمل في الخلفية، ولا نسخة جزئية
/// تظهر في القائمة كأنها سليمة، والقاعدة تبقى كما كانت.
/// </summary>
public sealed class BackupCancellationTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"bunyan-cancel-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private BackupService Service(TestDb t, BunyanDbContext db) =>
        new(db, t.Session, t.Authorizer, t.Audit(db), _folder);

    [Fact]
    public async Task A_cancelled_backup_leaves_no_file_behind()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await t.PostAsync(t.Request(3_000));

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Service(t, db).CreateAsync(cancellation.Token));

        Assert.False(Directory.Exists(_folder) && Directory.EnumerateFiles(_folder).Any());
    }

    [Fact]
    public async Task A_failing_dump_tool_leaves_no_partial_file()
    {
        if (!TestDb.UsePostgres)
            return;

        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await t.PostAsync(t.Request(4_000));

        // أداة تُنشئ ملفًا ثم تفشل: الملف الجزئي يجب ألا يبقى.
        var script = Path.Combine(Path.GetTempPath(), $"fail-dump-{Guid.NewGuid():N}.sh");
        await File.WriteAllTextAsync(script, "#!/bin/sh\nfor last; do :; done\necho partial > \"$last\"\nexit 1\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Environment.SetEnvironmentVariable("BUNYAN_PG_DUMP", script);
        try
        {
            var failure = await Assert.ThrowsAsync<BunyanException>(() => Service(t, db).CreateAsync());
            Assert.Contains("pg_dump", failure.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BUNYAN_PG_DUMP", null);
            File.Delete(script);
        }

        Assert.False(Directory.Exists(_folder) && Directory.EnumerateFiles(_folder).Any());
    }

    [Fact]
    public async Task A_failed_restore_leaves_the_database_untouched()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await t.PostAsync(t.Request(9_000));

        Directory.CreateDirectory(_folder);
        // ملف باسم نسخة لكنه ليس قاعدة: الفحص يرفضه قبل أي استبدال.
        await File.WriteAllTextAsync(Path.Combine(_folder, "bunyan-broken.db"), "not a database");

        var failure = await Assert.ThrowsAsync<BunyanException>(
            () => Service(t, db).RestoreAsync("bunyan-broken.db"));
        Assert.Equal(BunyanError.InvalidRequest, failure.Error);

        await using var probe = t.NewContext();
        Assert.Equal(1, await probe.Documents.CountAsync());
        Assert.Equal(9_000, await probe.JournalLines.SumAsync(l => l.Debit));
    }
}
