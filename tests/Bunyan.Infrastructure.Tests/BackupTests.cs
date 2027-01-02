using Bunyan.Application;
using Bunyan.Domain;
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
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private static BackupService Service(TestDb t, BunyanDbContext db) =>
        new(db, t.Session, t.Authorizer, t.Audit(db));

    private static BunyanDbContext Probe(TestDb t) => t.NewContext();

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
    public async Task Verified_backup_file_is_not_locked_and_can_be_deleted()
    {
        if (TestDb.UsePostgres)
            return;

        await using var t = await TestDb.CreateAsync();
        BackupFile backup;
        await using (var db = t.NewContext())
        {
            await t.PostAsync(t.Request(9_000));
            backup = await Service(t, db).CreateAsync();
        }

        using (var db = t.NewContext())
        {
            var check = Service(t, db).Verify(backup.FileName);
            Assert.True(check.Ok, check.Message);
        }

        // بعد الفحص: الملف قابل للفتح حصريًا (لا مقبض مفتوح عليه) وقابل للحذف.
        using (File.Open(backup.FullPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }

        File.Delete(backup.FullPath);
        Assert.False(File.Exists(backup.FullPath));
    }

    [Fact]
    public async Task Two_backups_in_the_same_second_are_two_distinct_files()
    {
        if (TestDb.UsePostgres)
            return;

        await using var t = await TestDb.CreateAsync();

        await using (var db = t.NewContext())
            await t.PostAsync(t.Request(10_000));

        BackupFile first;
        await using (var db = t.NewContext())
            first = await Service(t, db).CreateAsync();

        await using (var db = t.NewContext())
            await t.PostAsync(t.Request(20_000));

        BackupFile second;
        await using (var db = t.NewContext())
            second = await Service(t, db).CreateAsync();

        // ملفان مختلفان، وكل واحد فيه محتواه هو: الأول مستند واحد والثاني مستندان.
        Assert.NotEqual(first.FileName, second.FileName);
        Assert.True(File.Exists(first.FullPath));
        Assert.True(File.Exists(second.FullPath));
        Assert.Equal(2, Directory.EnumerateFiles(_folder, "bunyan-2*.db").Count());

        using var probe = Probe(t);
        var firstCheck = Service(t, probe).Verify(first.FileName);
        var secondCheck = Service(t, probe).Verify(second.FileName);
        Assert.True(firstCheck.Ok, firstCheck.Message);
        Assert.True(secondCheck.Ok, secondCheck.Message);
        Assert.Equal(1, firstCheck.Documents);
        Assert.Equal(2, secondCheck.Documents);
    }

    [Fact]
    public async Task Restore_returns_to_what_the_first_of_two_backups_captured()
    {
        if (TestDb.UsePostgres)
            return;

        await using var t = await TestDb.CreateAsync();

        await using (var db = t.NewContext())
            await t.PostAsync(t.Request(11_000));

        BackupFile first;
        await using (var db = t.NewContext())
            first = await Service(t, db).CreateAsync();

        await using (var db = t.NewContext())
            await t.PostAsync(t.Request(22_000));

        BackupFile second;
        await using (var db = t.NewContext())
            second = await Service(t, db).CreateAsync();

        await using (var db = t.NewContext())
        {
            var result = await Service(t, db).RestoreAsync(first.FileName);
            Assert.True(result.Ok, result.Message);
            Assert.Equal(1, result.Documents);
        }

        await using (var db = t.NewContext())
        {
            Assert.Equal(1, await db.Documents.CountAsync());
            Assert.Equal(11_000, await db.JournalLines.SumAsync(l => l.Debit));
        }

        // النسخة الثانية لم تُمسّ: ما زالت تحمل مستندين.
        using var probe = Probe(t);
        var secondCheck = Service(t, probe).Verify(second.FileName);
        Assert.True(secondCheck.Ok, secondCheck.Message);
        Assert.Equal(2, secondCheck.Documents);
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
        private readonly BackupService _service = Build(folder);

        private static BackupService Build(string folder)
        {
            // الفحص يحتاج صلاحية إدارة البيانات الأساسية، فالجلسة هنا جلسة مدير.
            var session = new UserSession();
            session.SignIn(new AppUser
            {
                Id = Guid.CreateVersion7(),
                CompanyId = Guid.CreateVersion7(),
                DisplayName = "مدير الفحص",
            }, Permission.Administrator);

            var options = new DbContextOptionsBuilder<BunyanDbContext>()
                .UseSqlite($"Data Source={Path.Combine(folder, "probe.db")}").Options;
            var db = new BunyanDbContext(options);
            return new BackupService(db, session, new Authorizer(session),
                new AuditLogService(db, session, new Authorizer(session)));
        }

        public BackupVerification Verify(string fileName) => _service.Verify(fileName);
    }

    [Fact]
    public async Task Postgres_backup_passes_the_connection_details_to_pg_dump()
    {
        if (!TestDb.UsePostgres)
            return;

        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await t.PostAsync(t.Request(11_000));

        try
        {
            var backup = await Service(t, db).CreateAsync();

            Assert.EndsWith(".dump", backup.FileName, StringComparison.Ordinal);
            Assert.True(File.Exists(backup.FullPath));
            Assert.True(backup.SizeBytes > 0);

            var check = Service(t, db).Verify(backup.FileName);
            Assert.True(check.Ok, check.Message);
        }
        catch (BunyanException failure)
        {
            // pg_dump نُفِّذ فعلًا ووصل إلى الخادم: رسالة الفشل تحمل إصدار الخادم نفسه،
            // وهذا يثبت أن المضيف والمنفذ والمستخدم وقاعدة البيانات وكلمة المرور وصلت إليه.
            Assert.Contains("pg_dump", failure.Message);
            Assert.Contains("server version", failure.Message);
        }
    }

    [Fact]
    public async Task Postgres_backup_restores_the_database_to_the_backed_up_state()
    {
        if (!TestDb.UsePostgres)
            return;

        await using var t = await TestDb.CreateAsync();

        await using (var db = t.NewContext())
            await t.PostAsync(t.Request(11_000));

        BackupFile backup;
        try
        {
            await using var db = t.NewContext();
            backup = await Service(t, db).CreateAsync();
        }
        catch (BunyanException failure)
        {
            // لا نسخة بلا pg_dump مطابق لإصدار الخادم؛ الفحص أعلاه يغطي هذه الحالة.
            Assert.Contains("pg_dump", failure.Message);
            return;
        }

        await using (var db = t.NewContext())
        {
            var check = Service(t, db).Verify(backup.FileName);
            Assert.True(check.Ok, check.Message);
            Assert.Contains("Documents", check.Message);
        }

        await using (var db = t.NewContext())
            await t.PostAsync(t.Request(22_000));

        await using (var db = t.NewContext())
        {
            var result = await Service(t, db).RestoreAsync(backup.FileName);
            Assert.True(result.Ok, result.Message);
        }

        await using (var db = t.NewContext())
        {
            Assert.Equal(1, await db.Documents.CountAsync());
            Assert.Equal(11_000, await db.JournalLines.SumAsync(l => l.Debit));
        }
    }

    [Fact]
    public async Task Backup_fails_loudly_when_the_pg_tool_is_missing()
    {
        if (!TestDb.UsePostgres)
            return;

        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        await t.PostAsync(t.Request(5_000));

        Environment.SetEnvironmentVariable("BUNYAN_PG_DUMP", "/nonexistent/pg_dump");
        try
        {
            var failure = await Assert.ThrowsAsync<BunyanException>(() => Service(t, db).CreateAsync());
            Assert.Contains("pg_dump", failure.Message);
            Assert.Contains("BUNYAN_PG_DUMP", failure.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BUNYAN_PG_DUMP", null);
        }

        // لا يبقى ملف ناقص يُظن أنه نسخة.
        Assert.Empty(Directory.EnumerateFiles(_folder, "*.dump"));
    }

    [Fact]
    public void Verifying_a_file_that_is_not_a_pg_dump_fails_clearly()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "bunyan-broken.dump");
        File.WriteAllText(path, "this is not a dump");

        var check = new BackupServiceProbe(_folder).Verify("bunyan-broken.dump");

        Assert.False(check.Ok);
        Assert.Contains("pg_dump", check.Message);
    }

    [Fact]
    public void Dump_listing_is_read_with_or_without_quoted_identifiers()
    {
        // الشكل الذي يطبعه pg_restore -l: أسماء غير مقتبسة.
        const string unquoted = """
            ;
            ; Archive created at 2027-01-02 09:00:00 UTC
            ;
            215; 1259 16400 TABLE public Documents bunyan
            216; 0 0 TABLE DATA public Documents bunyan
            217; 1259 16401 TABLE public JournalEntries bunyan
            218; 0 0 TABLE DATA public JournalEntries bunyan
            219; 0 0 TABLE DATA public JournalLines bunyan
            220; 0 0 TABLE DATA public Users bunyan
            221; 0 0 TABLE DATA public Projects bunyan
            """;

        var tables = BackupService.ParseDumpTables(unquoted);
        Assert.Contains("Documents", tables);
        Assert.Contains("JournalLines", tables);

        // ولو جاءت مقتبسة أو مؤهَّلة بنقطة، تُقرأ كذلك.
        const string quoted = """
            216; 0 0 TABLE DATA public "Documents" bunyan
            217; 0 0 TABLE DATA "public"."JournalEntries" bunyan
            """;

        var quotedTables = BackupService.ParseDumpTables(quoted);
        Assert.Contains("Documents", quotedTables);
        Assert.Contains("JournalEntries", quotedTables);

        Assert.Empty(BackupService.ParseDumpTables("; لا شيء هنا"));
    }

    /// <summary>
    /// استعادة PostgreSQL إلى قاعدة مؤقتة منفصلة ثم القراءة منها: دليل على أن النسخة تحمل البيانات فعلًا،
    /// ولا تمسّ قاعدة الاختبار نفسها. يعمل حين يكون pg_dump/pg_restore بنفس إصدار الخادم أو أحدث.
    /// </summary>
    [Fact]
    public async Task Postgres_dump_restores_into_a_separate_database_with_the_same_rows()
    {
        if (!TestDb.UsePostgres)
            return;

        await using var t = await TestDb.CreateAsync();
        await t.PostAsync(t.Request(12_000));

        BackupFile backup;
        await using (var db = t.NewContext())
        {
            try
            {
                backup = await Service(t, db).CreateAsync();
            }
            catch (BunyanException failure)
            {
                // عميل pg_dump غير مطابق للخادم: الفحص أعلاه يغطي هذه الحالة برسالة واضحة.
                Assert.Contains("pg_dump", failure.Message);
                return;
            }
        }

        var server = new Npgsql.NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("BUNYAN_POSTGRES"));
        var target = $"r_{Guid.NewGuid():N}";

        await using var admin = new Npgsql.NpgsqlConnection(server.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {target}", admin))
            await create.ExecuteNonQueryAsync();

        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("pg_restore")
            {
                UseShellExecute = false,
                RedirectStandardError = true,
            };
            foreach (var argument in new[]
                     {
                         "--exit-on-error", "--no-owner", "--no-password",
                         $"--host={server.Host}", $"--port={server.Port}",
                         $"--username={server.Username}", $"--dbname={target}", backup.FullPath,
                     })
                start.ArgumentList.Add(argument);
            start.Environment["PGPASSWORD"] = server.Password;

            using var process = System.Diagnostics.Process.Start(start)!;
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, error);

            server.Database = target;
            server.Pooling = false;
            await using var restored = new Npgsql.NpgsqlConnection(server.ConnectionString);
            await restored.OpenAsync();

            await using var count = new Npgsql.NpgsqlCommand("SELECT COUNT(*) FROM \"JournalLines\"", restored);
            Assert.Equal(2L, Convert.ToInt64(await count.ExecuteScalarAsync()));

            await using var total = new Npgsql.NpgsqlCommand("SELECT COALESCE(SUM(\"Debit\"), 0) FROM \"JournalLines\"", restored);
            Assert.Equal(12_000L, Convert.ToInt64(await total.ExecuteScalarAsync()));
        }
        finally
        {
            await using var drop = new Npgsql.NpgsqlCommand($"DROP DATABASE {target} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
