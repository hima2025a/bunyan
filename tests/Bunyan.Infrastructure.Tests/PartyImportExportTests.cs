using System.Text;
using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// تصدير/استيراد دليل الأطراف: CSV يفتحه Excel، واستيراد يفحص كل الصفوف قبل الكتابة.
/// ملف فيه صف غير صالح يُرفض كله ولا يُكتب شيء.
/// </summary>
public sealed class PartyImportExportTests
{
    private static PartyImportExport Io(TestDb t, BunyanDbContext db) =>
        new(db, t.Session, t.Authorizer, t.Audit(db));

    private static Stream Csv(params string[] lines) =>
        new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n", lines)));

    [Fact]
    public async Task Export_has_bom_and_header_and_quotes_commas()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        await parties.CreateAsync(new SavePartyRequest(PartyKind.Customer, "C-1", "شركة الإسكان", "0100", null, "القاهرة, مصر"));
        await parties.CreateAsync(new SavePartyRequest(PartyKind.Subcontractor, "S-1", "مقاول النجارة", null, null, null));

        var bytes = await Io(t, db).ExportAsync();
        Assert.Equal(0xEF, bytes[0]);   // BOM: يفتح في Excel بترميز صحيح
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);

        var text = Encoding.UTF8.GetString(bytes);
        Assert.Contains("kind,code,name,phone,taxNumber,address", text);
        Assert.Contains("\"القاهرة, مصر\"", text);   // حقل فيه فاصلة مُقتبس
        Assert.Contains("Customer,C-1", text);
        Assert.Contains("Subcontractor,S-1", text);
    }

    [Fact]
    public async Task Import_creates_all_rows_when_the_whole_file_is_valid()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var result = await Io(t, db).ImportAsync(Csv(
            "kind,code,name,phone,taxNumber,address",
            "Customer,C-10,عميل أول,0100,100,القاهرة",
            "Subcontractor,S-10,مقاول أول,,,"));

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Created);

        await using var check = t.NewContext();
        Assert.Equal(2, await check.Parties.CountAsync());
    }

    [Fact]
    public async Task One_bad_row_refuses_the_whole_file_and_writes_nothing()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var result = await Io(t, db).ImportAsync(Csv(
            "kind,code,name,phone,taxNumber,address",
            "Customer,C-11,عميل سليم,,,",
            "Customer,,عميل بلا كود,,,",
            "Supplier,X-1,نوع غير معروف,,,"));

        Assert.Equal(0, result.Created);
        Assert.Equal(2, result.Errors.Count);
        Assert.Contains(result.Errors, e => e.Contains("سطر 3"));
        Assert.Contains(result.Errors, e => e.Contains("سطر 4"));

        await using var check = t.NewContext();
        Assert.Empty(await check.Parties.ToListAsync());   // لم تُكتب حتى الصفوف السليمة
    }

    [Fact]
    public async Task Duplicate_code_inside_the_file_or_in_the_directory_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        await parties.CreateAsync(new SavePartyRequest(PartyKind.Customer, "C-12", "موجود", null, null, null));

        var result = await Io(t, db).ImportAsync(Csv(
            "kind,code,name",
            "Customer,C-12,مكرر مع الدليل",
            "Customer,C-13,جديد",
            "Customer,C-13,مكرر داخل الملف"));

        Assert.Equal(0, result.Created);
        Assert.Equal(2, result.Errors.Count);
        await using var check = t.NewContext();
        Assert.Single(await check.Parties.ToListAsync());
    }

    [Fact]
    public async Task Viewer_cannot_import()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var viewer = TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.ViewAccounting, "مطّلع");
        var io = new PartyImportExport(db, viewer, new Authorizer(viewer), new AuditLogService(db, viewer, new Authorizer(viewer)));

        var failure = await Assert.ThrowsAsync<BunyanException>(() =>
            io.ImportAsync(Csv("kind,code,name", "Customer,C-14,عميل")));
        Assert.Equal(BunyanError.NotAuthorized, failure.Error);
    }
}
