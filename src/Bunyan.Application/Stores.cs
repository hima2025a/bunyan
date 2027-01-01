using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record StoreItemView(Guid Id, string Code, string Name, string Unit, decimal QuantityOnHand, long AverageCost, bool IsActive);

public sealed record CreateStoreItemRequest(string Code, string Name, string Unit);

public sealed record StoreLineInput(Guid ItemId, decimal Quantity, long UnitCost);

public sealed record StoreLineView(Guid Id, Guid ItemId, string ItemCode, string ItemName, string Unit, decimal Quantity, long UnitCost, long Amount);

public sealed record StoreDocumentSummary(
    Guid Id, StoreDocumentKind Kind, Guid? ProjectId, string? ProjectCode, DateOnly DocumentDate,
    StoreStatus Status, long Total, int LineCount, Guid? DocumentId);

public sealed record StoreDocumentDetail(
    Guid Id, StoreDocumentKind Kind, Guid? ProjectId, string? ProjectCode, Guid? SupplierId,
    DateOnly DocumentDate, StoreStatus Status, long Total, string? Notes, Guid? DocumentId,
    IReadOnlyList<StoreLineView> Lines);

public sealed record CreateStoreDocumentRequest(
    StoreDocumentKind Kind, Guid? ProjectId, Guid? SupplierId, DateOnly DocumentDate, string? Notes,
    IReadOnlyList<StoreLineInput> Lines);

/// <summary>المخازن: أصناف وأرصدة، توريد وصرف على المشروع. الترحيل بصلاحية ترحيل المستندات.</summary>
public interface IStoreService
{
    Task<IReadOnlyList<StoreItemView>> ItemsAsync(CancellationToken ct = default);
    Task<StoreItemView> CreateItemAsync(CreateStoreItemRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<StoreDocumentSummary>> DocumentsAsync(StoreDocumentKind? kind = null, Guid? projectId = null, CancellationToken ct = default);
    Task<StoreDocumentDetail> GetAsync(Guid documentId, CancellationToken ct = default);
    Task<StoreDocumentDetail> CreateAsync(CreateStoreDocumentRequest request, CancellationToken ct = default);
    Task<StoreDocumentDetail> PostAsync(Guid documentId, Guid operationId, CancellationToken ct = default);
}
