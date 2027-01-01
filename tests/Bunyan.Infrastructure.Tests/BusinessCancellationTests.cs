using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// إلغاء المستندات التجارية من الشاشة: المرحّل يُلغى بقيد عكسي وتُحدَّث حالته معًا،
/// والمسودة بحالة فقط، والسبب مطلوب، والصلاحية مطلوبة.
/// </summary>
public sealed class BusinessCancellationTests
{
    private static BusinessCancellationService Service(TestDb t, BunyanDbContext db, UserSession? session = null)
    {
        var active = session ?? t.Session;
        var authorizer = new Authorizer(active);
        var audit = new AuditLogService(db, active, authorizer);
        return new BusinessCancellationService(db, active, authorizer, audit,
            new CancellationService(db, authorizer, active, audit));
    }

    private static async Task<Guid> PostedCertificateAsync(TestDb t, BunyanDbContext db)
    {
        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-CANCEL", "مشروع الإلغاء", "عميل", "C-7", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = new CertificateService(db, t.Authorizer, t.Session, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31),
            0, 0, null, [new CertificateLineInput("أعمال", "م3", 1, 1_000_00L)]));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());
        return certificate.Id;
    }

    [Fact]
    public async Task Cancelling_a_posted_certificate_reverses_its_entry_and_marks_it_cancelled()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var certificateId = await PostedCertificateAsync(t, db);

        var cancelled = await Service(t, db).CancelCertificateAsync(certificateId,
            new CancelBusinessDocumentRequest(new DateOnly(2027, 2, 10), "خطأ في الكميات"));

        Assert.Equal(CertificateStatus.Cancelled, cancelled.Status);

        await using var check = t.NewContext();
        var certificate = await check.Certificates.SingleAsync(c => c.Id == certificateId);
        Assert.Equal(CertificateStatus.Cancelled, certificate.Status);

        var document = await check.Documents.SingleAsync(d => d.Id == certificate.DocumentId);
        Assert.Equal(DocumentStatus.Cancelled, document.Status);

        // القيد العكسي موجود، والدفاتر متوازنة
        Assert.Equal(2, await check.JournalEntries.CountAsync(e => e.DocumentId == document.Id));
        Assert.Equal(await check.JournalLines.SumAsync(l => l.Debit), await check.JournalLines.SumAsync(l => l.Credit));

        Assert.True(await check.AuditEntries.AnyAsync(a => a.Action == AuditAction.CertificateCancelled));
    }

    [Fact]
    public async Task Reason_and_permission_are_required()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var certificateId = await PostedCertificateAsync(t, db);

        var noReason = await Assert.ThrowsAsync<BunyanException>(() => Service(t, db).CancelCertificateAsync(
            certificateId, new CancelBusinessDocumentRequest(new DateOnly(2027, 2, 10), "  ")));
        Assert.Equal(BunyanError.InvalidRequest, noReason.Error);

        var viewer = TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.ViewAccounting, "مطّلع");
        var noPermission = await Assert.ThrowsAsync<BunyanException>(() => Service(t, db, viewer).CancelCertificateAsync(
            certificateId, new CancelBusinessDocumentRequest(new DateOnly(2027, 2, 10), "سبب")));
        Assert.Equal(BunyanError.NotAuthorized, noPermission.Error);
    }

    [Fact]
    public async Task Cancelling_twice_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var certificateId = await PostedCertificateAsync(t, db);

        await Service(t, db).CancelCertificateAsync(certificateId,
            new CancelBusinessDocumentRequest(new DateOnly(2027, 2, 10), "سبب"));

        await using var second = t.NewContext();
        var again = await Assert.ThrowsAsync<BunyanException>(() => Service(t, second).CancelCertificateAsync(
            certificateId, new CancelBusinessDocumentRequest(new DateOnly(2027, 2, 11), "سبب آخر")));
        Assert.Equal(BunyanError.AlreadyCancelled, again.Error);
    }

    [Fact]
    public async Task Draft_purchase_is_cancelled_without_a_reversal_entry()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-CANCEL2", "مشروع الإلغاء ٢", "عميل", "C-8", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var purchases = new PurchaseService(db, t.Authorizer, t.Session, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));
        var supplier = await purchases.CreateSupplierAsync(new CreateSupplierRequest("SUP-C", "مورد الإلغاء", null, null));
        var invoice = await purchases.CreateAsync(new CreatePurchaseRequest(
            supplier.Id, project.Id, new DateOnly(2027, 1, 20), null, null,
            [new PurchaseLineInput("بند", "طن", 1, 100_00L)]));

        var cancelled = await Service(t, db).CancelPurchaseAsync(invoice.Id,
            new CancelBusinessDocumentRequest(new DateOnly(2027, 1, 25), "فاتورة مكررة"));

        Assert.Equal(PurchaseStatus.Cancelled, cancelled.Status);
        await using var check = t.NewContext();
        Assert.Empty(await check.JournalEntries.ToListAsync());   // المسودة لم تُرحّل أصلًا
    }
}

/// <summary>إلغاء مستند مخصَّص عليه من دفعات: يُرفض برسالة تسمّي التخصيص، ولا يبقى مبلغ معلّق على مستند ملغى.</summary>
public sealed class CancellationWithAllocationsTests
{
    private static BusinessCancellationService Service(TestDb t, BunyanDbContext db)
    {
        var authorizer = t.Authorizer;
        var audit = t.Audit(db);
        return new BusinessCancellationService(db, t.Session, authorizer, audit,
            new CancellationService(db, authorizer, t.Session, audit));
    }

    [Fact]
    public async Task Cancelling_a_certificate_with_allocations_is_refused_and_names_them()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-ALC", "مشروع التخصيص والإلغاء", "عميل", "C-9", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = new CertificateService(db, t.Authorizer, t.Session, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Subcontractor, "مقاول التخصيص",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
            [new CertificateLineInput("أعمال", "م3", 1, 500_00L)]));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        var payments = new PaymentService(db, t.Authorizer, t.Session, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));
        await payments.CreateAsync(new CreatePaymentRequest(
            "مقاول التخصيص", project.Id, new DateOnly(2027, 2, 1), 200_00L, PaymentMethod.Cash, null, null,
            [new PaymentAllocationInput(certificate.Id, PaymentDocumentKind.Certificate, 200_00L)]),
            Guid.CreateVersion7());

        var failure = await Assert.ThrowsAsync<BunyanException>(() => Service(t, db).CancelCertificateAsync(
            certificate.Id, new CancelBusinessDocumentRequest(new DateOnly(2027, 2, 10), "إلغاء")));

        Assert.Equal(BunyanError.InvalidRequest, failure.Error);
        Assert.Contains("تخصيص", failure.Message);

        await using var check = t.NewContext();
        var stored = await check.Certificates.SingleAsync(c => c.Id == certificate.Id);
        Assert.Equal(CertificateStatus.Posted, stored.Status);      // لم يُلغَ
        var document = await check.Documents.SingleAsync(d => d.Id == stored.DocumentId);
        Assert.Equal(DocumentStatus.Posted, document.Status);       // ولا قيد عكسي
    }
}
