using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// النسخ الاحتياطي والاستعادة. ملف النسخة يُكتب في مجلد مستندات المستخدم
/// («BUNYAN Backups» داخل المستندات) ليجده بسهولة، ويمكن تغيير المجلد من Bunyan:Backup:Folder.
/// الاستعادة تفحص الملف أولًا وتأخذ نسخة أمان من الحالة الحالية قبل الاستبدال.
/// </summary>
public sealed class BackupService(BunyanDbContext db, IUserContext session, IAuthorizer authorizer, IAuditLog audit)
    : IBackupService
{
    private static readonly string[] RequiredTables = ["Documents", "JournalEntries", "JournalLines", "Users", "Projects"];

    // النسخ لا تتزاحم: عملية واحدة في المرة داخل العملية الواحدة، والاسم لا يُعاد استخدامه أبدًا.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public string Folder { get; } = BackupFolder();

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
            path = UniquePath("");
            if (db.Database.IsSqlite())
                BackupSqlite(SqlitePath(), path);
            else
                await BackupPostgresAsync(path, ct);
        }
        finally
        {
            Gate.Release();
        }

        var fileName = Path.GetFileName(path);
        var info = new FileInfo(path);
        await audit.RecordAsync(new AuditEvent(AuditAction.BackupCreated, "Backup", null,
            $"{fileName} ({info.Length} بايت) في {Folder}", session.DisplayName, session.UserId, session.CompanyId), ct);

        return new BackupFile(fileName, path, info.Length, info.CreationTimeUtc);
    }

    public IReadOnlyList<BackupFile> List()
    {
        if (!Directory.Exists(Folder))
            return [];

        return Directory.EnumerateFiles(Folder, "bunyan-*.db")
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.Name, StringComparer.Ordinal)
            .Select(f => new BackupFile(f.Name, f.FullName, f.Length, f.CreationTimeUtc))
            .ToList();
    }

    public BackupVerification Verify(string fileName)
    {
        var path = ResolvePath(fileName);
        if (!File.Exists(path))
            return new BackupVerification(false, "الملف غير موجود.", 0, 0, 0, path);

        var size = new FileInfo(path).Length;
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

    public async Task<BackupVerification> RestoreAsync(string fileName, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);

        var path = ResolvePath(fileName);
        var check = Verify(fileName);
        if (!check.Ok)
            throw new BunyanException(BunyanError.InvalidRequest, $"لا يمكن الاستعادة: {check.Message}");

        if (!db.Database.IsSqlite())
            throw new BunyanException(BunyanError.InvalidRequest,
                "استعادة PostgreSQL تُنفَّذ بأدوات PostgreSQL (pg_restore) من نسخة pg_dump، وليست من داخل النظام.");

        var live = SqlitePath();

        // نسخة أمان من الحالة الحالية قبل أي استبدال، فلا تضيع الحالة لو كان الملف قديمًا بالخطأ.
        Directory.CreateDirectory(Folder);

        await Gate.WaitAsync(ct);
        string safety;
        try
        {
            safety = UniquePath("before-restore-");
            BackupSqlite(live, safety);
        }
        finally
        {
            Gate.Release();
        }

        SqliteConnection.ClearAllPools();
        File.Copy(path, live, overwrite: true);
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
        // Pooling=False على الطرفين: ملف النسخة ليس ملف قاعدة يشغّلها النظام، ولا يجوز أن يبقى مقبض عليه.
        using var source = new SqliteConnection($"Data Source={sourcePath};Pooling=False");
        source.Open();
        using var destination = new SqliteConnection($"Data Source={destinationPath};Pooling=False");
        destination.Open();
        source.BackupDatabase(destination);
    }

    private static async Task BackupPostgresAsync(string path, CancellationToken ct)
    {
        var dump = path[..^3] + ".dump";
        var startInfo = new System.Diagnostics.ProcessStartInfo("pg_dump")
        {
            RedirectStandardError = true, RedirectStandardOutput = true,
        };
        startInfo.ArgumentList.Add("-Fc");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add(dump);

        try
        {
            using var process = System.Diagnostics.Process.Start(startInfo)
                ?? throw new BunyanException(BunyanError.InvalidRequest, "تعذّر تشغيل pg_dump.");
            var error = await process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0)
                throw new BunyanException(BunyanError.InvalidRequest,
                    $"pg_dump فشل: {error.Trim()}. النسخ الاحتياطي لـPostgreSQL يحتاج pg_dump في المسار (PATH).");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new BunyanException(BunyanError.InvalidRequest,
                "النسخ الاحتياطي لـPostgreSQL يحتاج أداة pg_dump على الجهاز. للنسخ من داخل النظام استخدم مزوّد SQLite.");
        }
    }

    /// <summary>
    /// اسم ملف جديد غير موجود: طابع زمني بالميلي ثانية، ولو وُجد نفس الاسم يُضاف عدّاد.
    /// لا يُعاد استخدام اسم ملف قائم أبدًا، فلا تُفقد نسخة سابقة بصمت.
    /// </summary>
    private string UniquePath(string prefix)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        var candidate = Path.Combine(Folder, $"bunyan-{prefix}{stamp}.db");
        var counter = 1;
        while (File.Exists(candidate))
            candidate = Path.Combine(Folder, $"bunyan-{prefix}{stamp}-{++counter}.db");
        return candidate;
    }

    private string ResolvePath(string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (!name.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
            name += ".db";
        return Path.Combine(Folder, name);
    }

    private static int Count(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\";";
        return Convert.ToInt32(command.ExecuteScalar());
    }
}
