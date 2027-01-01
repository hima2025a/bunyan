using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record PartyView(
    Guid Id, PartyKind Kind, string Code, string Name,
    string? Phone, string? TaxNumber, string? Address, bool IsActive);

public sealed record SavePartyRequest(
    PartyKind Kind, string Code, string Name, string? Phone, string? TaxNumber, string? Address);

/// <summary>سطر في كشف حساب طرف: تاريخ، مستند، مدين، دائن، والرصيد الجاري.</summary>
public sealed record PartyStatementLine(
    DateOnly Date, string Document, string Reference, long Debit, long Credit, long Balance);

/// <summary>كشف حساب عميل أو مقاول باطن. الرصيد موجب = مستحق للطرف، سالب = مستحق عليه.</summary>
public sealed record PartyStatementView(
    Guid PartyId, PartyKind Kind, string Code, string Name,
    long ClosingBalance, IReadOnlyList<PartyStatementLine> Lines, string Note);

public interface IPartyService
{
    Task<IReadOnlyList<PartyView>> ListAsync(PartyKind? kind = null, CancellationToken ct = default);
    Task<PartyView> CreateAsync(SavePartyRequest request, CancellationToken ct = default);
    Task<PartyView> UpdateAsync(Guid partyId, SavePartyRequest request, CancellationToken ct = default);
    Task<PartyView> SetActiveAsync(Guid partyId, bool active, CancellationToken ct = default);

    /// <summary>كشف حساب الطرف من المستندات المرحّلة، بالربط أولًا ثم بالاسم النصي.</summary>
    Task<PartyStatementView> StatementAsync(Guid partyId, CancellationToken ct = default);
}
