using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// المعاملة الواحدة: المستند التشغيلي وقيده المحاسبي وسطر التدقيق إمّا تُحفظ كلها أو لا يُحفظ شيء.
/// الفشل يُحاكى عند حفظ سطر التدقيق — أي بعد أن يكون المستند والقيد قد كُتبا داخل المعاملة —
/// فيُشترط ألا يبقى منهما أثر.
/// </summary>
public sealed class TransactionAtomicityTests
{
    private static PaymentService Payments(TestDb t, BunyanDbContext db) =>
        new(db, t.Authorizer, t.Session, t.Audit(db), new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    private static ExpenseService Expenses(TestDb t, BunyanDbContext db) =>
        new(db, t.Authorizer, t.Session, t.Audit(db), new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    [Fact]
    public async Task Failed_audit_rolls_back_the_payment_its_document_and_its_entry()
    {
        await using var t = await TestDb.CreateAsync(new FailAudit(AuditAction.PaymentCreated));
        await using var db = t.NewContext();

        await Assert.ThrowsAnyAsync<Exception>(() => Payments(t, db).CreateAsync(
            new CreatePaymentRequest("مورد الفشل", null, new DateOnly(2027, 1, 10), 1_000_00L,
                PaymentMethod.Cash, "س-1", null),
            Guid.CreateVersion7()));

        await using var probe = t.NewContext();
        Assert.Equal(0, await probe.Payments.CountAsync());
        Assert.Equal(0, await probe.Documents.CountAsync());
        Assert.Equal(0, await probe.JournalEntries.CountAsync());
        Assert.Equal(0, await probe.JournalLines.CountAsync());
    }

    [Fact]
    public async Task Failed_audit_rolls_back_the_expense_its_document_and_its_entry()
    {
        await using var t = await TestDb.CreateAsync(new FailAudit(AuditAction.ExpenseCreated));
        await using var db = t.NewContext();

        await Assert.ThrowsAnyAsync<Exception>(() => Expenses(t, db).CreateAsync(
            new CreateExpenseRequest(null, ExpenseCategory.Admin, new DateOnly(2027, 1, 12), "مصروف فاشل", 500_00L,
                PaymentMethod.Cash, null, null),
            Guid.CreateVersion7()));

        await using var probe = t.NewContext();
        Assert.Equal(0, await probe.Expenses.CountAsync());
        Assert.Equal(0, await probe.Documents.CountAsync());
        Assert.Equal(0, await probe.JournalEntries.CountAsync());
    }

    [Fact]
    public async Task Failed_audit_leaves_the_certificate_a_draft_with_no_entry()
    {
        await using var t = await TestDb.CreateAsync(new FailAudit(AuditAction.CertificatePosted));
        await using var db = t.NewContext();

        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-ATOM", "مشروع الذرّية", "عميل", "C-9", new DateOnly(2027, 1, 1), 1_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = TestDb.Certificates(db, t.Session);
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Client, "عميل الذرّية",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
            [new CertificateLineInput("أعمال", "م3", 1, 100_00L)]));
        await certificates.ApproveAsync(certificate.Id);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            certificates.PostAsync(certificate.Id, Guid.CreateVersion7()));

        await using var probe = t.NewContext();
        var stored = await probe.Certificates.SingleAsync(c => c.Id == certificate.Id);
        Assert.Equal(CertificateStatus.Approved, stored.Status);
        Assert.Null(stored.DocumentId);
        Assert.Equal(0, await probe.Documents.CountAsync());
        Assert.Equal(0, await probe.JournalEntries.CountAsync());
    }

    /// <summary>يُفشل أي حفظ يحمل سطر تدقيق بالإجراء المطلوب، بعد أن تكون بقية العملية قد كُتبت داخل المعاملة.</summary>
    private sealed class FailAudit(AuditAction action) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            var pending = eventData.Context?.ChangeTracker.Entries<AuditEntry>()
                .Any(e => e.State == EntityState.Added && e.Entity.Action == action) ?? false;

            if (pending)
                throw new InvalidOperationException("فشل مُحاكى عند حفظ سطر التدقيق.");

            return base.SavingChangesAsync(eventData, result, ct);
        }
    }
}
