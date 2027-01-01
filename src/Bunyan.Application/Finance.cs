using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record FinanceMovementView(
    Guid Id,
    Guid ProjectId,
    string ProjectCode,
    string ProjectName,
    MovementType Type,
    string PartyName,
    DateOnly MovementDate,
    long Amount,
    string? Notes,
    Guid DocumentId);

public sealed record CreateMovementRequest(
    Guid ProjectId,
    MovementType Type,
    string PartyName,
    DateOnly MovementDate,
    long Amount,
    string? Notes);

/// <summary>رصيد حركة على مستوى مشروع وجهة: ما دخل، ما خرج، والباقي.</summary>
public sealed record MovementBalance(
    Guid ProjectId,
    string ProjectCode,
    string PartyName,
    MovementType Type,
    long Total,
    int Count);

/// <summary>
/// الدفعات المقدمة والمحتجزات. الإنشاء يتطلب ترحيل المستندات لأنه يُنشئ قيدًا،
/// والقراءة تتطلب عرض الحسابات.
/// </summary>
public interface IFinanceMovementService
{
    Task<IReadOnlyList<FinanceMovementView>> ListAsync(Guid? projectId = null, MovementType? type = null, CancellationToken ct = default);
    Task<FinanceMovementView> CreateAsync(CreateMovementRequest request, Guid operationId, CancellationToken ct = default);
    Task<IReadOnlyList<MovementBalance>> BalancesAsync(Guid? projectId = null, CancellationToken ct = default);
}
