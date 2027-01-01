using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

public sealed class PostingService(BunyanDbContext db) : IPostingService
{
    public async Task<Document> PostAsync(PostingRequest request, CancellationToken ct = default)
    {
        JournalRules.EnsureBalanced(request.Lines);

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var year = request.DocDateUtc.Year;
        var document = new Document
        {
            CompanyId = request.CompanyId,
            DocType = request.DocType,
            Year = year,
            Number = await NextNumberAsync(request.CompanyId, request.DocType, year, ct),
            DocDateUtc = request.DocDateUtc,
            Status = DocumentStatus.Posted,
            OperationId = request.OperationId,
            ProjectId = request.ProjectId,
        };
        db.Documents.Add(document);

        var entry = new JournalEntry { CompanyId = request.CompanyId, DocumentId = document.Id };
        foreach (var line in request.Lines)
        {
            entry.Lines.Add(new JournalLine
            {
                CompanyId = request.CompanyId,
                EntryId = entry.Id,
                AccountId = line.AccountId,
                ProjectId = line.ProjectId,
                Debit = line.Debit,
                Credit = line.Credit,
            });
        }
        db.JournalEntries.Add(entry);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return document;
    }

    // جملة واحدة ذرية تعمل على SQLite وPostgreSQL.
    private async Task<long> NextNumberAsync(Guid companyId, string docType, int year, CancellationToken ct)
    {
        var numbers = await db.Database.SqlQuery<long>($"""
            INSERT INTO "DocumentSequences" ("CompanyId", "DocType", "Year", "LastNumber")
            VALUES ({companyId}, {docType}, {year}, 1)
            ON CONFLICT ("CompanyId", "DocType", "Year")
            DO UPDATE SET "LastNumber" = "DocumentSequences"."LastNumber" + 1
            RETURNING "LastNumber" AS "Value"
            """).ToListAsync(ct);
        return numbers.Single();
    }
}
