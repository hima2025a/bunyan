using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record CancellationRequest(Guid CompanyId, Guid DocumentId, DateOnly ReversalDate, string Reason);

public interface ICancellationService
{
    Task<Document> CancelAsync(CancellationRequest request, CancellationToken ct = default);
}
