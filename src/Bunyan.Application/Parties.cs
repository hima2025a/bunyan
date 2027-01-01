using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record PartyView(
    Guid Id, PartyKind Kind, string Code, string Name,
    string? Phone, string? TaxNumber, string? Address, bool IsActive);

public sealed record SavePartyRequest(
    PartyKind Kind, string Code, string Name, string? Phone, string? TaxNumber, string? Address);

public interface IPartyService
{
    Task<IReadOnlyList<PartyView>> ListAsync(PartyKind? kind = null, CancellationToken ct = default);
    Task<PartyView> CreateAsync(SavePartyRequest request, CancellationToken ct = default);
    Task<PartyView> UpdateAsync(Guid partyId, SavePartyRequest request, CancellationToken ct = default);
    Task<PartyView> SetActiveAsync(Guid partyId, bool active, CancellationToken ct = default);
}
