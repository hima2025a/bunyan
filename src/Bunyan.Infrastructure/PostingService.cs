using System.Security.Cryptography;
using System.Text;
using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// الترحيل = مستند + قيد متوازن، في معاملة واحدة. استخدم DbContext جديدًا لكل عملية.
/// أي فشل في المنتصف (مفتاح أجنبي، Trigger، تكرار) يُلغي المعاملة كلها:
/// لا مستند، ولا قيد، ولا رقم مستهلك من المسلسل.
/// </summary>
public sealed class PostingService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext user, IAuditLog audit)
    : IPostingService
{
    public async Task<Document> PostAsync(PostingRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.PostDocuments);
        EnsureSameCompany(user, request.CompanyId);
        Validate(request);
        var hash = Hash(request);

        // لو كان المستدعي فتح معاملة (مستند + قيد + تدقيق معًا) نُكمل داخلها ولا نفتح ثانية.
        var ownsTransaction = db.Database.CurrentTransaction is null;

        try
        {
            return await PostInTransactionAsync(request, hash, ownsTransaction, ct);
        }
        catch (DbUpdateException) when (ownsTransaction)
        {
            // المعاملة أُغلقت قبل الوصول إلى هنا (Savepoint أو Rollback)، فالقاعدة كما كانت.
            // طلب متزامن بنفس OperationId سبقنا: نُعيد نتيجته بدل الخطأ.
            db.ChangeTracker.Clear();
            if (await FindAsync(request, ct) is { } winner)
                return SameOrThrow(winner, hash);
            throw;
        }
    }

    private async Task<Document> PostInTransactionAsync(
        PostingRequest request, string hash, bool ownsTransaction, CancellationToken ct)
    {
        await using var tx = ownsTransaction ? await db.Database.BeginTransactionAsync(ct) : null;

        if (await FindAsync(request, ct) is { } existing)
            return SameOrThrow(existing, hash);

        await db.EnsurePeriodOpenAsync(request.CompanyId, request.DocDate, ct);
        await EnsureAccountsAsync(request, ct);

        var document = new Document
        {
            CompanyId = request.CompanyId,
            DocType = request.DocType,
            Year = request.DocDate.Year,
            Number = await NextNumberAsync(request, ct),
            DocDate = request.DocDate,
            CreatedAtUtc = DateTime.UtcNow,
            Status = DocumentStatus.Posted,
            OperationId = request.OperationId,
            RequestHash = hash,
            ProjectId = request.ProjectId,
            CreatedByUserId = user.UserId,
        };
        db.Documents.Add(document);

        var entry = new JournalEntry
        {
            CompanyId = request.CompanyId,
            DocumentId = document.Id,
            EntryDate = request.DocDate,
        };
        entry.Lines.AddRange(request.Lines.Select(l => new JournalLine
        {
            CompanyId = request.CompanyId,
            EntryId = entry.Id,
            AccountId = l.AccountId,
            ProjectId = l.ProjectId ?? request.ProjectId,
            Debit = l.Debit,
            Credit = l.Credit,
        }));
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync(ct);

        entry.IsSealed = true;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.DocumentPosted, "Document", document.Id,
            $"نوع {document.DocType} رقم {document.Number} بتاريخ {document.DocDate:yyyy-MM-dd} بمبلغ {request.Lines.Sum(l => l.Debit)}"), ct);

        if (tx is not null)
            await tx.CommitAsync(ct);

        return document;
    }

    /// <summary>لا يعمل مستخدم على بيانات شركة أخرى، حتى لو مرّر رقمها بنفسه.</summary>
    internal static void EnsureSameCompany(IUserContext user, Guid companyId)
    {
        if (user.CompanyId is { } current && current != companyId)
            throw new BunyanException(BunyanError.CompanyMismatch, "لا يمكن العمل على بيانات شركة أخرى.");
    }

    private static void Validate(PostingRequest request)
    {
        if (request.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(request.DocType))
            throw new BunyanException(BunyanError.InvalidRequest, "OperationId ونوع المستند مطلوبان.");

        JournalRules.EnsureBalanced(request.Lines);

        if (request.Lines.Any(l => l.CompanyId != Guid.Empty && l.CompanyId != request.CompanyId))
            throw new BunyanException(BunyanError.CompanyMismatch, "سطر يتبع شركة أخرى.");

        if (request.ProjectId is { } project && request.Lines.Any(l => l.ProjectId is { } p && p != project))
            throw new BunyanException(BunyanError.ProjectMismatch, "مشروع السطر يختلف عن مشروع المستند.");
    }

    private static string Hash(PostingRequest r)
    {
        var lines = r.Lines
            .Select(l => $"{l.AccountId}:{l.ProjectId ?? r.ProjectId}:{l.Debit}:{l.Credit}")
            .Order(StringComparer.Ordinal);
        var text = $"{r.CompanyId}|{r.DocType}|{r.DocDate:yyyy-MM-dd}|{r.ProjectId}|{string.Join(';', lines)}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private Task<Document?> FindAsync(PostingRequest r, CancellationToken ct) =>
        db.Documents.SingleOrDefaultAsync(
            d => d.CompanyId == r.CompanyId && d.OperationId == r.OperationId, ct);

    private static Document SameOrThrow(Document existing, string hash) =>
        existing.RequestHash == hash
            ? existing
            : throw new BunyanException(BunyanError.DuplicateOperation,
                "OperationId مستخدم لعملية ببيانات مختلفة.");

    private async Task EnsureAccountsAsync(PostingRequest r, CancellationToken ct)
    {
        var ids = r.Lines.Select(l => l.AccountId).Distinct().ToList();
        var postable = await db.Accounts.CountAsync(
            a => a.CompanyId == r.CompanyId && a.IsPostable && ids.Contains(a.Id), ct);
        if (postable != ids.Count)
            throw new BunyanException(BunyanError.AccountNotPostable, "حساب غير موجود أو لا يقبل الترحيل.");
    }

    // جملة واحدة ذرية تعمل على SQLite وPostgreSQL، وتُلغى مع المعاملة.
    private async Task<long> NextNumberAsync(PostingRequest r, CancellationToken ct)
    {
        var year = r.DocDate.Year;
        var numbers = await db.Database.SqlQuery<long>($"""
            INSERT INTO "DocumentSequences" ("CompanyId", "DocType", "Year", "LastNumber")
            VALUES ({r.CompanyId}, {r.DocType}, {year}, 1)
            ON CONFLICT ("CompanyId", "DocType", "Year")
            DO UPDATE SET "LastNumber" = "DocumentSequences"."LastNumber" + 1
            RETURNING "LastNumber" AS "Value"
            """).ToListAsync(ct);
        return numbers.Single();
    }
}
