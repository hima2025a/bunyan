using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// الضريبة: تُحسب مرة واحدة وتُحفظ على المستند (نسبة + قيمة)، وتُقيَّد على حسابها في القيد،
/// فإقرار الضريبة يُقرأ من القيود لا من إعداد متغيّر.
/// </summary>
public sealed class TaxTests
{
    private static CertificateService Certificates(TestDb t, BunyanDbContext db) =>
        new(db, t.Authorizer, t.Session, t.Audit(db), new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    private static async Task<Guid> ProjectAsync(TestDb t)
    {
        await using var db = t.NewContext();
        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-TAX", "مشروع الضريبة", "عميل", "C-5", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));
        return project.Id;
    }

    [Fact]
    public async Task Client_certificate_posts_vat_to_its_own_account()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var projectId = await ProjectAsync(t);
        var certificates = Certificates(t, db);

        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            projectId, CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31),
            0, 0, null, [new CertificateLineInput("أعمال", "م3", 1, 1_000_00L)], null, 1400));

        Assert.Equal(1400, certificate.TaxRateBasisPoints);
        Assert.Equal(140_00L, certificate.TaxValue);   // ١٤٪ من ١٠٠٠

        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        await using var check = t.NewContext();
        var vat = await check.Accounts.SingleAsync(a => a.Code == "2150");
        var vatLine = await check.JournalLines.SingleAsync(l => l.AccountId == vat.Id);
        Assert.Equal(140_00L, vatLine.Credit);
        Assert.Equal(0, vatLine.Debit);

        var receivable = await check.Accounts.SingleAsync(a => a.Code == "1210");
        Assert.Equal(1_140_00L, (await check.JournalLines.SingleAsync(l => l.AccountId == receivable.Id)).Debit);

        // القيد متوازن
        Assert.Equal(await check.JournalLines.SumAsync(l => l.Debit), await check.JournalLines.SumAsync(l => l.Credit));
    }

    [Fact]
    public async Task Subcontractor_certificate_debits_input_vat()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var projectId = await ProjectAsync(t);
        var certificates = Certificates(t, db);

        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            projectId, CertificateKind.Subcontractor, "مقاول", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31),
            0, 0, null, [new CertificateLineInput("نجارة", "م3", 1, 500_00L)], null, 1400));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        await using var check = t.NewContext();
        var vat = await check.Accounts.SingleAsync(a => a.Code == "1250");
        Assert.Equal(70_00L, (await check.JournalLines.SingleAsync(l => l.AccountId == vat.Id)).Debit);
    }

    [Fact]
    public async Task Purchase_invoice_stores_tax_and_posts_it()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var projectId = await ProjectAsync(t);
        var purchases = new PurchaseService(db, t.Authorizer, t.Session, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

        var supplier = await purchases.CreateSupplierAsync(new CreateSupplierRequest("SUP-T", "مورد", null, null));
        var invoice = await purchases.CreateAsync(new CreatePurchaseRequest(
            supplier.Id, projectId, new DateOnly(2027, 1, 15), "ف-1", null,
            [new PurchaseLineInput("حديد", "طن", 1, 1_000_00L)], 1400));

        Assert.Equal(140_00L, invoice.TaxValue);
        await purchases.PostAsync(invoice.Id, Guid.CreateVersion7());

        await using var check = t.NewContext();
        var vat = await check.Accounts.SingleAsync(a => a.Code == "1250");
        Assert.Equal(140_00L, (await check.JournalLines.SingleAsync(l => l.AccountId == vat.Id)).Debit);
        var payable = await check.Accounts.SingleAsync(a => a.Code == "2110");
        Assert.Equal(1_140_00L, (await check.JournalLines.SingleAsync(l => l.AccountId == payable.Id)).Credit);
    }

    [Fact]
    public async Task Vat_report_reads_posted_entries_not_a_setting()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var projectId = await ProjectAsync(t);
        var certificates = Certificates(t, db);

        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            projectId, CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31),
            0, 0, null, [new CertificateLineInput("أعمال", "م3", 1, 2_000_00L)], null, 1400));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        await using var check = t.NewContext();
        var reports = new FinancialReportService(check, t.Authorizer, t.Session);
        var report = await reports.VatAsync(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31));

        Assert.Equal(280_00L, report.OutputVat);
        Assert.Equal(0, report.InputVat);
        Assert.Equal(280_00L, report.NetDue);

        // خارج الفترة: صفر
        var outside = await reports.VatAsync(new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 28));
        Assert.Equal(0, outside.NetDue);
    }
}
