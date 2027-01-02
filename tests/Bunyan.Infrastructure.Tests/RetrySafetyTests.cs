using System.Text;
using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// إعادة إرسال نفس الطلب: ماذا يحدث فعلًا في المرفقات واستيراد CSV؟
/// هذا الملف يثبت السلوك الحالي قبل أي تعديل، فلا يُضاف شيء بلا سبب.
/// </summary>
public sealed class RetrySafetyTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"bunyan-retry-{Guid.NewGuid():N}");

    public RetrySafetyTests() => Environment.SetEnvironmentVariable("BUNYAN_ATTACHMENTS_FOLDER", _folder);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("BUNYAN_ATTACHMENTS_FOLDER", null);
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private static AttachmentService Attachments(TestDb t, BunyanDbContext db) =>
        new(db, t.Session, t.Authorizer, t.Audit(db));

    private static Stream Bytes(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    private static async Task<Guid> CertificateAsync(TestDb t, BunyanDbContext db)
    {
        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-RTY", "مشروع التكرار", "عميل", "C-21", new DateOnly(2027, 1, 1), 1_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = TestDb.Certificates(db, t.Session);
        return (await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31),
            0, 0, null, [new CertificateLineInput("أعمال", "م3", 1, 1_000_00L)]))).Id;
    }

    [Fact]
    public async Task A_repeated_attachment_upload_with_one_operation_id_saves_one_file()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var certificateId = await CertificateAsync(t, db);
        var service = Attachments(t, db);
        var operationId = Guid.CreateVersion7();

        var first = await service.UploadAsync("Certificate", certificateId, "عقد.pdf", "application/pdf",
            Bytes("contract"), null, operationId);
        var second = await service.UploadAsync("Certificate", certificateId, "عقد.pdf", "application/pdf",
            Bytes("contract"), null, operationId);

        Assert.Equal(first.Id, second.Id);

        await using var probe = t.NewContext();
        Assert.Equal(1, await probe.Attachments.CountAsync(a => a.EntityId == certificateId));
        Assert.Single(Directory.EnumerateFiles(_folder, "*.pdf", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Re_importing_the_same_csv_does_not_write_the_parties_twice()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var io = new PartyImportExport(db, t.Session, t.Authorizer, t.Audit(db));

        const string csv = "kind,code,name\nCustomer,CL-R1,عميل مكرر\nSubcontractor,SC-R1,مقاول مكرر\n";

        var first = await io.ImportAsync(Bytes(csv));
        Assert.Equal(2, first.Created);
        Assert.Empty(first.Errors);

        // إعادة الإرسال: الأكواد موجودة، فالملف يُرفض كله ولا يُكتب صف واحد.
        var second = await io.ImportAsync(Bytes(csv));
        Assert.Equal(0, second.Created);
        Assert.NotEmpty(second.Errors);

        await using var probe = t.NewContext();
        Assert.Equal(1, await probe.Parties.CountAsync(p => p.Code == "CL-R1"));
        Assert.Equal(1, await probe.Parties.CountAsync(p => p.Code == "SC-R1"));
    }
}
