namespace Bunyan.Application;

/// <summary>ملف نسخة احتياطية موجود على القرص.</summary>
public sealed record BackupFile(string FileName, string FullPath, long SizeBytes, DateTime CreatedAtUtc);

/// <summary>نتيجة فحص ملف نسخة احتياطية قبل الاعتماد عليه أو الاستعادة منه.</summary>
public sealed record BackupVerification(
    bool Ok, string Message, int Documents, int JournalEntries, long SizeBytes, string FullPath);

public interface IBackupService
{
    /// <summary>مجلد النسخ الاحتياطية الفعلي على هذا الجهاز (يُعرض للمستخدم في الشاشة والدليل).</summary>
    string Folder { get; }

    Task<BackupFile> CreateAsync(CancellationToken ct = default);

    IReadOnlyList<BackupFile> List();

    /// <summary>يفحص الملف: سلامة القاعدة، وجود الجداول الأساسية، وعدد المستندات والقيود.</summary>
    BackupVerification Verify(string fileName);

    /// <summary>
    /// يستعيد من نسخة احتياطية: يفحصها، يأخذ نسخة أمان من الحالة الحالية، ثم يستبدل القاعدة.
    /// SQLite: استبدال ملف القاعدة. PostgreSQL: pg_restore --clean على نفس القاعدة، بنفس بيانات الاتصال.
    /// </summary>
    Task<BackupVerification> RestoreAsync(string fileName, CancellationToken ct = default);
}
