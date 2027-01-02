using System.Diagnostics;
using System.Text.RegularExpressions;
using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bunyan.Infrastructure;

/// <summary>
/// النسخ الاحتياطي والاستعادة. ملف النسخة يُكتب في مجلد مستندات المستخدم
/// («BUNYAN Backups» داخل المستندات) ليجده بسهولة، ويمكن تغيير المجلد من Bunyan:Backup:Folder.
/// النسخة لا تُعلَن ناجحة قبل فحصها: SQLite تُفحص سلامتها وجداولها، وPostgreSQL يُقرأ فهرس نسختها بـpg_restore.
/// الاستعادة تفحص الملف أولًا وتأخذ نسخة أمان من الحالة الحالية قبل الاستبدال، على المزوّدين.
/// </summary>
public sealed class BackupService(
    BunyanDbContext db, IUserContext session, IAuthorizer authorizer, IAuditLog audit, string? folder = null)
    : IBackupService
{
    private static readonly string[] RequiredTables = ["Documents", "JournalEntries", "JournalLines", "Users", "Projects"];

    // النسخ لا تتزاحم: عملية واحدة في المرة داخل العملية الواحدة، والاسم لا يُعاد استخدامه أبدًا.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>مجلد النسخ لهذه الخدمة: يُمرَّر صريحًا في الاختبارات فلا يتشارك اختباران متغيّرًا عامًّا.</summary>
    public string Folder { get; } = folder ?? BackupFolder();

    private bool IsPostgres => !db.Database.IsSqlite();

    /// <summary>امتداد ملف النسخة على هذا المزوّد: قاعدة SQLite كاملة، أو نسخة pg_dump المضغوطة.</summary>
    public string Extension => IsPostgres ? ".dump" : ".db";

    public static string BackupFolder()
    {
        var configured = Environment.GetEnvironmentVariable("BUNYAN_BACKUP_FOLDER");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents))
            documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(documents))
            documents = AppContext.BaseDirectory;

        return Path.Combine(documents, "BUNYAN Backups");
    }

    public async Task<BackupFile> CreateAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);

        Directory.CreateDirectory(Folder);

        await Gate.WaitAsync(ct);
        string path;
        try
        {
            // الاسم يحمل أجزاء من الثانية، ولو تكرّر لأي سبب يُضاف رقم بدل الكتابة فوق نسخة موجودة.
            path = UniquePath("", Extension);
            try
            {
                if (IsPostgres)
                    await DumpPostgresAsync(path, ct);
                else
                    BackupSqlite(SqlitePath(), path);
            }
            catch
            {
                // فشل أو إلغاء في منتصف النسخ: يُحذف الملف الجزئي فلا يظهر في القائمة كنسخة.
                TryDelete(path);
                throw;
            }
        }
        finally
        {
            Gate.Release();
        }

        // لا يُعلَن النجاح قبل الفحص: نسخة ناقصة أو فارغة تُحذف ويُقال السبب، فلا يعتمد المستخدم على ملف تالف.
        var check = VerifyCore(Path.GetFileName(path));
        if (!check.Ok)
        {
            TryDelete(path);
            throw new BunyanException(BunyanError.InvalidRequest,
                $"لم تكتمل النسخة الاحتياطية: {check.Message}");
        }

        var fileName = Path.GetFileName(path);
        var info = new FileInfo(path);
        await audit.RecordAsync(new AuditEvent(AuditAction.BackupCreated, "Backup", null,
            $"{fileName} ({info.Length} بايت) في {Folder} — {check.Message}", session.DisplayName, session.UserId, session.CompanyId), ct);

        return new BackupFile(fileName, path, info.Length, info.CreationTimeUtc);
    }

    public IReadOnlyList<BackupFile> List()
    {
        // أسماء النسخ ومسارها ليست معلومة عامة: إدارة البيانات الأساسية وحدها تراها.
        authorizer.Ensure(Permission.ManageMasterData);

        if (!Directory.Exists(Folder))
            return [];

        return Directory.EnumerateFiles(Folder, "bunyan-*")
            .Where(p => p.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
                        || p.EndsWith(".dump", StringComparison.OrdinalIgnoreCase))
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.Name, StringComparer.Ordinal)
            .Select(f => new BackupFile(f.Name, f.FullName, f.Length, f.CreationTimeUtc))
            .ToList();
    }

    public BackupVerification Verify(string fileName)
    {
        authorizer.Ensure(Permission.ManageMasterData);
        return VerifyWithoutPermission(fileName);
    }

    /// <summary>فحص بلا فحص صلاحية: يُستدعى من عمليات الخدمة نفسها بعد التحقق منها.</summary>
    private BackupVerification VerifyCore(string fileName) => VerifyWithoutPermission(fileName);

    private BackupVerification VerifyWithoutPermission(string fileName)
    {
        var path = ResolvePath(fileName);
        if (path is null || !File.Exists(path))
            return new BackupVerification(false, "الملف غير موجود.", 0, 0, 0, path ?? fileName);

        var size = new FileInfo(path).Length;
        if (size == 0)
            return new BackupVerification(false, "الملف فارغ (٠ بايت).", 0, 0, 0, path);

        return path.EndsWith(".dump", StringComparison.OrdinalIgnoreCase)
            ? VerifyDump(path, size)
            : VerifySqlite(path, size);
    }

    private static BackupVerification VerifySqlite(string path, long size)
    {
        try
        {
            // Pooling=False + using: لا يبقى مقبض مفتوح على ملف النسخة، فيمكن للمستخدم حذفه أو نقله بعد الفحص.
            using var connection = OpenReadOnly(path);

            using (var integrity = connection.CreateCommand())
            {
                integrity.CommandText = "PRAGMA integrity_check;";
                var result = integrity.ExecuteScalar()?.ToString();
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                    return new BackupVerification(false, $"فحص السلامة فشل: {result}", 0, 0, size, path);
            }

            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var list = connection.CreateCommand())
            {
                list.CommandText = "SELECT name FROM sqlite_master WHERE type='table';";
                using var reader = list.ExecuteReader();
                while (reader.Read())
                    tables.Add(reader.GetString(0));
            }

            var missing = RequiredTables.Where(t => !tables.Contains(t)).ToList();
            if (missing.Count > 0)
                return new BackupVerification(false, $"الملف ليس قاعدة BUNYAN: جداول مفقودة ({string.Join(", ", missing)}).", 0, 0, size, path);

            var documents = Count(connection, "Documents");
            var entries = Count(connection, "JournalEntries");
            return new BackupVerification(true,
                $"نسخة سليمة: {documents} مستند و{entries} قيد.", documents, entries, size, path);
        }
        catch (SqliteException failure)
        {
            return new BackupVerification(false, $"تعذّر فتح الملف كقاعدة SQLite: {failure.Message}", 0, 0, size, path);
        }
    }

    /// <summary>فحص نسخة pg_dump: يُقرأ فهرسها بـpg_restore، فلا تُقبل نسخة اقتُطع تحميلها في المنتصف.</summary>
    private static BackupVerification VerifyDump(string path, long size)
    {
        var (exit, output, error) = RunSync(PgTool("pg_restore", "BUNYAN_PG_RESTORE"), ["-l", path]);
        if (exit != 0)
            return new BackupVerification(false,
                $"تعذّر قراءة نسخة pg_dump: {FirstLine(error)}", 0, 0, size, path);

        var tables = ParseDumpTables(output);

        if (tables.Count == 0)
            return new BackupVerification(false,
                "نسخة pg_dump لا تحمل أي جدول بيانات. أول أسطر الفهرس: " + Excerpt(output), 0, 0, size, path);

        var missing = RequiredTables.Where(t => !tables.Contains(t)).ToList();
        if (missing.Count > 0)
            return new BackupVerification(false,
                $"النسخة ليست قاعدة BUNYAN: جداول مفقودة ({string.Join(", ", missing)}). "
                + $"الجداول في النسخة: {string.Join(", ", tables.Order(StringComparer.Ordinal))}", 0, 0, size, path);

        return new BackupVerification(true,
            $"نسخة pg_dump سليمة: {tables.Count} جدولًا منها Documents وJournalEntries وUsers.", 0, 0, size, path);
    }

    /// <summary>
    /// يقرأ أسماء الجداول من فهرس pg_restore -l.
    /// السطر يأتي بأحد شكلين: `TABLE DATA public Documents owner` أو `TABLE DATA public "Documents" owner`،
    /// وربما `TABLE DATA "public"."Documents"`. لا يُعتمد على وجود علامات الاقتباس.
    /// </summary>
    internal static HashSet<string> ParseDumpTables(string listing)
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in listing.Split('\n'))
        {
            var marker = line.IndexOf("TABLE DATA", StringComparison.OrdinalIgnoreCase);
            if (marker < 0)
                continue;

            var rest = line[(marker + "TABLE DATA".Length)..].Trim();
            if (rest.Length == 0)
                continue;

            var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                continue;

            // الأول اسم المخطط والثاني اسم الجدول، إلا إذا جاء الاسم مؤهَّلًا بنقطة في الأول.
            var raw = parts.Length >= 2 && !parts[0].Contains('.') ? parts[1] : parts[0];
            raw = raw.Replace("\"", "");

            var dot = raw.LastIndexOf('.');
            var name = dot >= 0 ? raw[(dot + 1)..] : raw;

            if (name.Length > 0)
                tables.Add(name);
        }

        return tables;
    }

    private static string Excerpt(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(5).Select(l => l.Trim());
        var joined = string.Join(" | ", lines);
        return joined.Length <= 400 ? joined : joined[..400];
    }

    public async Task<BackupVerification> RestoreAsync(string fileName, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);

        var path = ResolvePath(fileName);
        var check = VerifyCore(fileName);
        if (!check.Ok || path is null)
            throw new BunyanException(BunyanError.InvalidRequest, $"لا يمكن الاستعادة: {check.Message}");

        Directory.CreateDirectory(Folder);

        // نسخة أمان من الحالة الحالية قبل أي استبدال، فلا تضيع الحالة لو كان الملف قديمًا بالخطأ.
        await Gate.WaitAsync(ct);
        string safety;
        try
        {
            safety = UniquePath("before-restore-", Extension);
            if (IsPostgres)
                await DumpPostgresAsync(safety, ct);
            else
                BackupSqlite(SqlitePath(), safety);
        }
        finally
        {
            Gate.Release();
        }

        if (IsPostgres)
        {
            await RestorePostgresAsync(path, ct);
            var documents = await LiveDocumentsAsync(ct);
            await audit.RecordAsync(new AuditEvent(AuditAction.BackupRestored, "Backup", null,
                $"استعادة PostgreSQL من {Path.GetFileName(path)}؛ نسخة الأمان {Path.GetFileName(safety)}", session.DisplayName, session.UserId, session.CompanyId), ct);
            return check with { Message = $"تمت الاستعادة من {Path.GetFileName(path)}: {documents} مستند. نسخة الأمان: {Path.GetFileName(safety)}" };
        }

        var live = SqlitePath();
        SqliteConnection.ClearAllPools();

        // واجهة النسخ في SQLite لا نسخ الملف: الكتابة فوق ملف قاعدة عاملة بنسخ ملف
        // قد تُفسدها مع WAL/الجريدة، أما BackupDatabase فتكتب الصفحات داخل معاملة القاعدة.
        BackupSqlite(path, live);
        SqliteConnection.ClearAllPools();

        await audit.RecordAsync(new AuditEvent(AuditAction.BackupRestored, "Backup", null,
            $"استعادة من {fileName}؛ نسخة الأمان {Path.GetFileName(safety)}", session.DisplayName, session.UserId, session.CompanyId), ct);

        return check with { Message = $"تمت الاستعادة من {fileName}: {check.Message} نسخة الأمان: {Path.GetFileName(safety)}" };
    }

    // ---------- أدوات داخلية ----------

    private string SqlitePath()
    {
        var builder = new SqliteConnectionStringBuilder(db.Database.GetConnectionString());
        var dataSource = builder.DataSource;
        return Path.IsPathRooted(dataSource) ? dataSource : Path.GetFullPath(dataSource);
    }

    /// <summary>اتصال قراءة فقط بلا تجميع: يُغلق ويُحرَّر فورًا، فلا يقفل ملفًا يملكه المستخدم.</summary>
    private static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        connection.Open();
        return connection;
    }

    private static void BackupSqlite(string sourcePath, string destinationPath)
    {
        // Pooling=False على الطرفين: ملف النسخة ليس ملف قاعدة يشغّله النظام، ولا يجوز أن يبقى مقبض عليه.
        using var source = new SqliteConnection($"Data Source={sourcePath};Pooling=False");
        source.Open();
        using var destination = new SqliteConnection($"Data Source={destinationPath};Pooling=False");
        destination.Open();
        source.BackupDatabase(destination);
    }

    /// <summary>
    /// pg_dump ببيانات الاتصال نفسها التي يعمل بها النظام: المضيف والمنفذ والمستخدم وقاعدة البيانات،
    /// وكلمة المرور في المتغيّر PGPASSWORD لا في سطر الأوامر (فلا تظهر في قائمة العمليات ولا في السجلات).
    /// </summary>
    private async Task DumpPostgresAsync(string path, CancellationToken ct)
    {
        var connection = PostgresConnection();
        var arguments = new List<string>
        {
            "-Fc", "--no-owner", "-f", path,
            "-h", connection.Host,
            "-p", connection.Port.ToString(),
            "-U", connection.Username,
            "-d", connection.Database,
        };

        var (exit, _, error) = await RunAsync(PgTool("pg_dump", "BUNYAN_PG_DUMP"), arguments, connection.Password, ct);
        if (exit != 0)
            throw new BunyanException(BunyanError.InvalidRequest, $"pg_dump فشل: {FirstLine(error)}");
    }

    /// <summary>استعادة PostgreSQL: تفرّغ الاتصالات، ثم pg_restore --clean داخل معاملة واحدة على القاعدة الحالية.</summary>
    private async Task RestorePostgresAsync(string path, CancellationToken ct)
    {
        var connection = PostgresConnection();
        NpgsqlConnection.ClearAllPools();
        await db.Database.CloseConnectionAsync();

        var arguments = new List<string>
        {
            "--clean", "--if-exists", "--no-owner", "--single-transaction", path,
            "-h", connection.Host,
            "-p", connection.Port.ToString(),
            "-U", connection.Username,
            "-d", connection.Database,
        };

        var (exit, _, error) = await RunAsync(PgTool("pg_restore", "BUNYAN_PG_RESTORE"), arguments, connection.Password, ct);
        if (exit != 0)
            throw new BunyanException(BunyanError.InvalidRequest,
                $"pg_restore فشل: {FirstLine(error)}. نسخة الأمان محفوظة في المجلد.");
    }

    private async Task<int> LiveDocumentsAsync(CancellationToken ct)
    {
        try
        {
            return await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM \"Documents\"")
                .SingleAsync(ct);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private NpgsqlConnectionStringBuilder PostgresConnection()
    {
        var connection = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
        if (string.IsNullOrWhiteSpace(connection.Host))
            throw new BunyanException(BunyanError.InvalidRequest, "سلسلة اتصال PostgreSQL لا تحمل مضيفًا.");
        if (string.IsNullOrWhiteSpace(connection.Database))
            throw new BunyanException(BunyanError.InvalidRequest,
                "سلسلة اتصال PostgreSQL لا تحمل اسم قاعدة البيانات، فلا يُنسخ مجهول.");
        return connection;
    }

    /// <summary>أداة PostgreSQL: تُقرأ من متغيّر بيئة إن حُدِّد مسارها، وإلا من PATH.</summary>
    private static string PgTool(string name, string variable) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } configured ? configured : name;

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(
        string fileName, IReadOnlyList<string> arguments, string? password, CancellationToken ct)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        if (!string.IsNullOrEmpty(password))
            info.Environment["PGPASSWORD"] = password;
        info.Environment["PGCONNECT_TIMEOUT"] = "15";

        try
        {
            using var process = Process.Start(info)
                ?? throw new BunyanException(BunyanError.InvalidRequest, $"تعذّر تشغيل {Path.GetFileName(fileName)}.");
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            try
            {
                await process.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                // إلغاء الطلب يقتل الأداة فورًا: لا تبقى عملية تكتب في الخلفية بعد أن رجع الطلب.
                Kill(process);
                throw;
            }

            return (process.ExitCode, await output, await error);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new BunyanException(BunyanError.InvalidRequest,
                $"الأداة {Path.GetFileName(fileName)} غير موجودة على هذا الجهاز. "
                + "نسخ PostgreSQL واستعادته يحتاجان أدوات pg_dump وpg_restore في PATH، أو حدّد مسارهما "
                + "بمتغيّري BUNYAN_PG_DUMP وBUNYAN_PG_RESTORE.");
        }
    }

    /// <summary>يقتل الأداة وشجرتها وينتظر خروجها، فلا تبقى عملية معلّقة بعد إلغاء الطلب.</summary>
    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // خرجت بين الفحص والقتل.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // لا صلاحية للقتل: العملية ستنتهي بنفسها، والملف الجزئي يُحذف أدناه.
        }

        try
        {
            process.WaitForExit(5_000);
        }
        catch (InvalidOperationException)
        {
            // خرجت بالفعل.
        }
    }

    private static (int ExitCode, string Output, string Error) RunSync(string fileName, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(info)
                ?? throw new BunyanException(BunyanError.InvalidRequest, $"تعذّر تشغيل {Path.GetFileName(fileName)}.");
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output, error);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (-1, "", $"الأداة {Path.GetFileName(fileName)} غير موجودة على هذا الجهاز.");
        }
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        return string.IsNullOrEmpty(line) ? "بلا رسالة" : line;
    }

    /// <summary>
    /// اسم ملف جديد غير موجود: طابع زمني بالميلي ثانية، ولو وُجد نفس الاسم يُضاف عدّاد.
    /// لا يُعاد استخدام اسم ملف قائم أبدًا، فلا تُفقد نسخة سابقة بصمت.
    /// </summary>
    private string UniquePath(string prefix, string extension)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        var candidate = Path.Combine(Folder, $"bunyan-{prefix}{stamp}{extension}");
        var counter = 1;
        while (File.Exists(candidate))
            candidate = Path.Combine(Folder, $"bunyan-{prefix}{stamp}-{++counter}{extension}");
        return candidate;
    }

    /// <summary>يقبل الاسم بامتداده أو بدونه، ويعيد المسار الكامل للملف الموجود فعلًا.</summary>
    private string? ResolvePath(string fileName)
    {
        var name = Path.GetFileName(fileName ?? "");
        if (name.Length == 0)
            return null;

        if (name.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".dump", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(Folder, name);

        foreach (var extension in new[] { ".db", ".dump" })
        {
            var candidate = Path.Combine(Folder, name + extension);
            if (File.Exists(candidate))
                return candidate;
        }

        return Path.Combine(Folder, name + ".db");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // ملف مقفول: يبقى على القرص لكنه لم يُعلَن ناجحًا.
        }
    }

    private static int Count(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\";";
        return Convert.ToInt32(command.ExecuteScalar());
    }
}
