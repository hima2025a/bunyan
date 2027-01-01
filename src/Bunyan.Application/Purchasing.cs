using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record SupplierView(Guid Id, string Code, string Name, string? Phone, string? TaxNumber, bool IsActive);

public sealed record CreateSupplierRequest(string Code, string Name, string? Phone, string? TaxNumber);

public sealed record PurchaseLineInput(string Description, string Unit, decimal Quantity, long UnitPrice);

public sealed record PurchaseLineView(Guid Id, string Description, string Unit, decimal Quantity, long UnitPrice, long Amount);

public sealed record PurchaseInvoiceSummary(
    Guid Id, Guid ProjectId, string ProjectCode, string SupplierName, DateOnly InvoiceDate,
    PurchaseStatus Status, long Total, int LineCount, Guid? DocumentId,
    int TaxRateBasisPoints = 0, long TaxValue = 0);

public sealed record PurchaseInvoiceDetail(
    Guid Id, Guid ProjectId, string ProjectCode, string ProjectName, Guid SupplierId, string SupplierName,
    DateOnly InvoiceDate, string? SupplierReference, PurchaseStatus Status, long Total, string? Notes,
    Guid? DocumentId, IReadOnlyList<PurchaseLineView> Lines,
    int TaxRateBasisPoints = 0, long TaxValue = 0);

public sealed record CreatePurchaseRequest(
    Guid SupplierId, Guid ProjectId, DateOnly InvoiceDate, string? SupplierReference, string? Notes,
    IReadOnlyList<PurchaseLineInput> Lines,
    int TaxRateBasisPoints = 0);

/// <summary>الموردون وفواتير المشتريات. التحرير بصلاحية إدارة البيانات الأساسية، والترحيل بترحيل المستندات.</summary>
public interface IPurchaseService
{
    Task<IReadOnlyList<SupplierView>> SuppliersAsync(CancellationToken ct = default);
    Task<SupplierView> CreateSupplierAsync(CreateSupplierRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<PurchaseInvoiceSummary>> ListAsync(Guid? projectId = null, CancellationToken ct = default);
    Task<PurchaseInvoiceDetail> GetAsync(Guid invoiceId, CancellationToken ct = default);
    Task<PurchaseInvoiceDetail> CreateAsync(CreatePurchaseRequest request, CancellationToken ct = default);
    Task<PurchaseInvoiceDetail> PostAsync(Guid invoiceId, Guid operationId, CancellationToken ct = default);
}
