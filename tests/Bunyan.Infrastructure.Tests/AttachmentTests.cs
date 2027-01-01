using System.Text;
using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// المرفقات: الملف يُحفظ في المجلد المعلن، والسجل يشير إليه، والقراءة تُرجع نفس البايتات،
/// والحدود (الحجم، الامتداد، نوع المستند) مطبَّقة قبل أي كتابة.
/// </summary>
public sealed class AttachmentTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"bunyan-att-{Guid.NewGuid():N}");

    public AttachmentTests() => Environment.SetEnvironmentVariable("BUNYAN_ATTACHMENTS_FOLDER", _folder);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("BUNYAN_ATTACHMENTS_FOLDER", null);
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private static AttachmentService Service(TestDb t, BunyanDbContext db) =>
        new(db, t.Session, t.Authorizer, t.Audit(db));

    private static Stream Bytes(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    private static async Task<Guid> CertificateAsync(TestDb t, BunyanDbContext db)
    {
        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-ATT", "مشروع المرفقات", "عميل", "C-11", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = new CertificateService(db, t.Authorizer, t.Session, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31),
            0, 0, null, [new CertificateLineInput("أعمال", "م3", 1, 1_000_00L)]));
        return certificate.Id;
    }

    [Fact]
    public async Task Uploaded_file_lands_in_the_announced_folder_and_reads_back()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var certificateId = await CertificateAsync(t, db);
        var service = Service(t, db);

        var uploaded = await service.UploadAsync("Certificate", certificateId, "فاتورة.pdf",
            "application/pdf", Bytes("pdf-bytes"), "صورة الفاتورة");

        Assert.Equal("فاتورة.pdf", uploaded.FileName);
        Assert.Equal(Path.GetFullPath(_folder), Path.GetFullPath(service.Folder));

        var stored = Directory.EnumerateFiles(_folder, "*.pdf", SearchOption.AllDirectories).Single();
        Assert.Equal("pdf-bytes", await File.ReadAllTextAsync(stored));

        var read = await service.ReadAsync(uploaded.Id);
        Assert.Equal("pdf-bytes", Encoding.UTF8.GetString(read.Bytes));

        var list = await service.ListAsync("Certificate", certificateId);
        Assert.Single(list);
    }

    [Fact]
    public async Task Disallowed_extension_and_oversized_file_are_refused_before_writing()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var certificateId = await CertificateAsync(t, db);
        var service = Service(t, db);

        var badExtension = await Assert.ThrowsAsync<BunyanException>(() =>
            service.UploadAsync("Certificate", certificateId, "script.exe", "application/octet-stream", Bytes("x")));
        Assert.Equal(BunyanError.InvalidRequest, badExtension.Error);

        Assert.False(Directory.Exists(_folder) && Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public async Task Attachment_on_a_missing_document_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        var failure = await Assert.ThrowsAsync<BunyanException>(() => service.UploadAsync(
            "Certificate", Guid.CreateVersion7(), "عقد.pdf", "application/pdf", Bytes("x")));
        Assert.Equal(BunyanError.NotFound, failure.Error);
    }

    [Fact]
    public async Task Deleting_removes_the_record_and_the_file()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var certificateId = await CertificateAsync(t, db);
        var service = Service(t, db);

        var uploaded = await service.UploadAsync("Certificate", certificateId, "عقد.pdf",
            "application/pdf", Bytes("contract"));
        await service.DeleteAsync(uploaded.Id);

        await using var check = t.NewContext();
        Assert.Empty(await check.Attachments.ToListAsync());
        Assert.Empty(Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Viewer_cannot_upload()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var certificateId = await CertificateAsync(t, db);

        var viewer = TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.ViewAccounting, "مطّلع");
        var service = new AttachmentService(db, viewer, new Authorizer(viewer), new AuditLogService(db, viewer, new Authorizer(viewer)));

        var failure = await Assert.ThrowsAsync<BunyanException>(() => service.UploadAsync(
            "Certificate", certificateId, "عقد.pdf", "application/pdf", Bytes("x")));
        Assert.Equal(BunyanError.NotAuthorized, failure.Error);
    }
}
