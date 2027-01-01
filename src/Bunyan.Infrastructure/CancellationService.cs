using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// الإلغاء = قيد عكسي مطابق + تغيير حالة المستند. استخدم DbContext جديدًا لكل عملية.
/// فحص المستندات المرتبطة (تحصيل على مستخلص مثلًا) يضاف مع وحداتها.
/// </summary>
public sealed class CancellationService(BunyanDbContext db) : ICancellationService
{
    public async Task<Document> CancelAsync(CancellationRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new BunyanException(BunyanError.InvalidRequest, "سبب الإلغاء مطلوب.");

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.LockDocumentAsync(request.CompanyId, request.DocumentId, ct);

            var document = await db.Documents.SingleOrDefaultAsync(
                    d => d.CompanyId == request.CompanyId && d.Id == request.DocumentId, ct)
                ?? throw new BunyanException(BunyanError.NotFound, "المستند غير موجود.");

            if (document.Status == DocumentStatus.Cancelled)
                throw AlreadyCancelled();
            if (document.Status != DocumentStatus.Posted)
                throw new BunyanException(BunyanError.InvalidRequest, "الإلغاء للمستندات المرحلة فقط.");
            if (request.ReversalDate < document.DocDate)
                throw new BunyanException(BunyanError.InvalidRequest, "تاريخ العكس قبل تاريخ المستند.");

            await db.EnsurePeriodOpenAsync(request.CompanyId, request.ReversalDate, ct);

            var original = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).SingleAsync(
                e => e.CompanyId == request.CompanyId && e.DocumentId == document.Id
                     && e.EntryPurpose == "Post", ct);

            var reversal = new JournalEntry
            {
                CompanyId = request.CompanyId,
                DocumentId = document.Id,
                EntryPurpose = "Reversal",
                ReversesEntryId = original.Id,
                EntryDate = request.ReversalDate,
            };
            reversal.Lines.AddRange(original.Lines.Select(l => new JournalLine
            {
                CompanyId = l.CompanyId,
                EntryId = reversal.Id,
                AccountId = l.AccountId,
                ProjectId = l.ProjectId,
                Debit = l.Credit,
                Credit = l.Debit,
            }));
            db.JournalEntries.Add(reversal);
            await db.SaveChangesAsync(ct);

            reversal.IsSealed = true;
            await db.SaveChangesAsync(ct);

            document.Status = DocumentStatus.Cancelled;
            document.CancelReason = request.Reason.Trim();
            document.CancelledAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            await tx.CommitAsync(ct);
            return document;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var cancelled = await db.Documents.AnyAsync(
                d => d.CompanyId == request.CompanyId && d.Id == request.DocumentId
                     && d.Status == DocumentStatus.Cancelled, ct);
            if (cancelled)
                throw AlreadyCancelled();
            throw;
        }
    }

    private static BunyanException AlreadyCancelled() =>
        new(BunyanError.AlreadyCancelled, "المستند ملغي بالفعل.");
}
