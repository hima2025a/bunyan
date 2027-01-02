using Bunyan.Application;
using Bunyan.Domain;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// أسماء النسخ الاحتياطية وفحصها ليست معلومة عامة: تحتاج صلاحية إدارة البيانات الأساسية.
/// مستخدم مطّلع مسجّل لا يستطيع سرد النسخ ولا فحصها.
/// </summary>
public sealed class BackupPermissionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"bunyan-bkperm-{Guid.NewGuid():N}");

    public BackupPermissionTests() => Environment.SetEnvironmentVariable("BUNYAN_BACKUP_FOLDER", _folder);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("BUNYAN_BACKUP_FOLDER", null);
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task A_viewer_cannot_list_or_verify_backups()
    {
        await using var t = await TestDb.CreateAsync();

        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "bunyan-x.db"), "not a database");

        await using var db = t.NewContext();
        var viewer = TestDb.SessionFor(Guid.CreateVersion7(), t.CompanyA, Permission.ViewAccounting, "مطّلع");
        var service = new BackupService(db, viewer, new Authorizer(viewer), new AuditLogService(db, viewer, new Authorizer(viewer)));

        var list = await Assert.ThrowsAsync<BunyanException>(() => Task.FromResult(service.List()));
        Assert.Equal(BunyanError.NotAuthorized, list.Error);

        var verify = await Assert.ThrowsAsync<BunyanException>(() => Task.FromResult(service.Verify("bunyan-x.db")));
        Assert.Equal(BunyanError.NotAuthorized, verify.Error);
    }

    [Fact]
    public async Task An_administrator_can_list_and_verify()
    {
        await using var t = await TestDb.CreateAsync();

        await using var db = t.NewContext();
        var admin = new BackupService(db, t.Session, t.Authorizer, t.Audit(db));

        // لا يُشترط وجود نسخة: المطلوب إثبات أن المدير يمرّ من بوابة الصلاحية.
        var listed = admin.List();
        Assert.Empty(listed);

        var check = admin.Verify("bunyan-missing.db");
        Assert.False(check.Ok);
        Assert.Contains("غير موجود", check.Message);
    }
}
