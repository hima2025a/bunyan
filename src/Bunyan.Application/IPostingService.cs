using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record PostingRequest(
    Guid CompanyId,
    string DocType,
    DateOnly DocDate,
    Guid OperationId,
    Guid? ProjectId,
    IReadOnlyList<JournalLine> Lines);

public interface IPostingService
{
    Task<Document> PostAsync(PostingRequest request, CancellationToken ct = default);
}
