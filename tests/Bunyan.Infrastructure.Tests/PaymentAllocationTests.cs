using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// تخصيص الدفعات على المستندات: مجموع التخصيص لا يتجاوز الدفعة، والمستند يخص نفس الجهة،
/// والمتبقي على المستند يُقرأ من التخصيصات لا من الاسم وحده.
/// </summary>
public sealed class PaymentAllocationTests
{
    private static PaymentService Payments(TestDb t, BunyanDbContext db) =>
        new(db, t.Authorizer, t.Session, t.Audit(db), new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    private static async Task<(Guid ProjectId, Guid CertificateId)> SubcontractorCertificateAsync(
        TestDb t, BunyanDbContext db, string payee, long amount)
    {
        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-ALLOC", "مشروع التخصيص", "عميل", "C-6", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = new CertificateService(db, t.Authorizer, t.Session, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Subcontractor, payee,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
            [new CertificateLineInput("أعمال", "م3", 1, amount)]));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        return (project.Id, certificate.Id);
    }

    [Fact]
    public async Task Payment_allocated_to_a_certificate_reduces_its_remaining()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (projectId, certificateId) = await SubcontractorCertificateAsync(t, db, "مقاول التخصيص", 500_00L);

        var payments = Payments(t, db);
        var open = await payments.OpenDocumentsAsync("مقاول التخصيص");
        Assert.Single(open);
        Assert.Equal(500_00L, open[0].Remaining);

        await payments.CreateAsync(new CreatePaymentRequest(
            "مقاول التخصيص", projectId, new DateOnly(2027, 2, 1), 200_00L, PaymentMethod.Cash, "س-1", null,
            [new PaymentAllocationInput(certificateId, PaymentDocumentKind.Certificate, 200_00L)]),
            Guid.CreateVersion7());

        var after = await payments.OpenDocumentsAsync("مقاول التخصيص");
        Assert.Single(after);
        Assert.Equal(200_00L, after[0].Allocated);
        Assert.Equal(300_00L, after[0].Remaining);
    }

    [Fact]
    public async Task Allocating_more_than_the_payment_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (projectId, certificateId) = await SubcontractorCertificateAsync(t, db, "مقاول التخصيص", 500_00L);

        var failure = await Assert.ThrowsAsync<BunyanException>(() => Payments(t, db).CreateAsync(
            new CreatePaymentRequest("مقاول التخصيص", projectId, new DateOnly(2027, 2, 1), 100_00L,
                PaymentMethod.Cash, null, null,
                [new PaymentAllocationInput(certificateId, PaymentDocumentKind.Certificate, 200_00L)]),
            Guid.CreateVersion7()));

        Assert.Equal(BunyanError.InvalidRequest, failure.Error);
        Assert.Empty(await db.Payments.ToListAsync());
    }

    [Fact]
    public async Task Allocating_to_a_document_of_another_party_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (projectId, certificateId) = await SubcontractorCertificateAsync(t, db, "مقاول التخصيص", 500_00L);

        var failure = await Assert.ThrowsAsync<BunyanException>(() => Payments(t, db).CreateAsync(
            new CreatePaymentRequest("جهة أخرى", projectId, new DateOnly(2027, 2, 1), 500_00L,
                PaymentMethod.Cash, null, null,
                [new PaymentAllocationInput(certificateId, PaymentDocumentKind.Certificate, 500_00L)]),
            Guid.CreateVersion7()));

        Assert.Equal(BunyanError.InvalidRequest, failure.Error);
    }

    [Fact]
    public async Task Allocating_more_than_what_is_open_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (projectId, certificateId) = await SubcontractorCertificateAsync(t, db, "مقاول التخصيص", 300_00L);

        var failure = await Assert.ThrowsAsync<BunyanException>(() => Payments(t, db).CreateAsync(
            new CreatePaymentRequest("مقاول التخصيص", projectId, new DateOnly(2027, 2, 1), 500_00L,
                PaymentMethod.Cash, null, null,
                [new PaymentAllocationInput(certificateId, PaymentDocumentKind.Certificate, 400_00L)]),
            Guid.CreateVersion7()));

        Assert.Equal(BunyanError.InvalidRequest, failure.Error);
    }
}

/// <summary>تعديل تخصيص قائم وفكّه: بعد الفك يمكن إلغاء المستند، وقبل الفك يُرفض الإلغاء.</summary>
public sealed class AllocationEditAndReleaseTests
{
    private static PaymentService Payments(TestDb t, BunyanDbContext db) =>
        new(db, t.Authorizer, t.Session, t.Audit(db), new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    private static BusinessCancellationService Cancellations(TestDb t, BunyanDbContext db) =>
        new(db, t.Session, t.Authorizer, t.Audit(db),
            new CancellationService(db, t.Authorizer, t.Session, t.Audit(db)));

    private static async Task<(Guid CertificateId, Guid PaymentId)> SetupAsync(TestDb t, BunyanDbContext db)
    {
        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-EDIT", "مشروع التعديل", "عميل", "C-10", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = new CertificateService(db, t.Authorizer, t.Session, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Subcontractor, "مقاول التعديل",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
            [new CertificateLineInput("أعمال", "م3", 1, 500_00L)]));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        var payment = await Payments(t, db).CreateAsync(new CreatePaymentRequest(
            "مقاول التعديل", project.Id, new DateOnly(2027, 2, 1), 300_00L, PaymentMethod.Cash, null, null,
            [new PaymentAllocationInput(certificate.Id, PaymentDocumentKind.Certificate, 200_00L)]),
            Guid.CreateVersion7());

        return (certificate.Id, payment.Id);
    }

    [Fact]
    public async Task Allocation_can_be_edited_and_then_released()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (certificateId, paymentId) = await SetupAsync(t, db);

        var payments = Payments(t, db);
        var allocation = (await payments.AllocationsAsync(paymentId)).Single();

        var updated = await payments.UpdateAllocationAsync(allocation.Id, 150_00L);
        Assert.Equal(150_00L, updated.Amount);

        var open = await payments.OpenDocumentsAsync("مقاول التعديل");
        Assert.Equal(150_00L, open.Single().Allocated);

        await payments.ReleaseAllocationAsync(allocation.Id);

        var after = await payments.OpenDocumentsAsync("مقاول التعديل");
        Assert.Equal(0, after.Single().Allocated);
        Assert.Equal(500_00L, after.Single().Remaining);
    }

    [Fact]
    public async Task Updating_an_allocation_beyond_the_document_remaining_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (_, paymentId) = await SetupAsync(t, db);

        var payments = Payments(t, db);
        var allocation = (await payments.AllocationsAsync(paymentId)).Single();

        var failure = await Assert.ThrowsAsync<BunyanException>(() =>
            payments.UpdateAllocationAsync(allocation.Id, 900_00L));
        Assert.Equal(BunyanError.InvalidRequest, failure.Error);
    }

    [Fact]
    public async Task Cancelling_is_refused_while_allocated_and_succeeds_after_release()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (certificateId, paymentId) = await SetupAsync(t, db);

        var refused = await Assert.ThrowsAsync<BunyanException>(() => Cancellations(t, db).CancelCertificateAsync(
            certificateId, new CancelBusinessDocumentRequest(new DateOnly(2027, 2, 10), "إلغاء")));
        Assert.Equal(BunyanError.InvalidRequest, refused.Error);
        Assert.Contains("تخصيص", refused.Message);

        var allocation = (await Payments(t, db).AllocationsAsync(paymentId)).Single();
        await Payments(t, db).ReleaseAllocationAsync(allocation.Id);

        var cancelled = await Cancellations(t, db).CancelCertificateAsync(
            certificateId, new CancelBusinessDocumentRequest(new DateOnly(2027, 2, 10), "إلغاء بعد الفك"));
        Assert.Equal(CertificateStatus.Cancelled, cancelled.Status);
    }
}
