using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record PostingRequest(
    Guid CompanyId,
    string DocType,
    DateTime DocDateUtc,
    Guid OperationId,
    Guid? ProjectId,
    IReadOnlyCollection<JournalLine> Lines);

public interface IPostingService
{
    Task<Document> PostAsync(PostingRequest request, CancellationToken ct = default);
}
