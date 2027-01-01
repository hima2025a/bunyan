using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record CertificateLineInput(string Description, string Unit, decimal Quantity, long UnitPrice);

public sealed record CertificateLineView(
    Guid Id, int SortOrder, string Description, string Unit, decimal Quantity, long UnitPrice, long Amount);

public sealed record CertificateSummary(
    Guid Id,
    CertificateKind Kind,
    string PayeeName,
    Guid ProjectId,
    string ProjectCode,
    string ProjectName,
    int Year,
    long Number,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    CertificateStatus Status,
    long GrossValue,
    long RetentionValue,
    long AdvanceValue,
    long NetValue,
    int LineCount,
    Guid? DocumentId,
    int TaxRateBasisPoints = 0,
    long TaxValue = 0);

public sealed record CertificateDetail(
    Guid Id,
    CertificateKind Kind,
    string PayeeName,
    Guid ProjectId,
    string ProjectCode,
    string ProjectName,
    int Year,
    long Number,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    CertificateStatus Status,
    int RetentionBasisPoints,
    int AdvanceBasisPoints,
    long GrossValue,
    long RetentionValue,
    long AdvanceValue,
    long NetValue,
    string? Notes,
    Guid? DocumentId,
    IReadOnlyList<CertificateLineView> Lines,
    int TaxRateBasisPoints = 0,
    long TaxValue = 0);

public sealed record CreateCertificateRequest(
    Guid ProjectId,
    CertificateKind Kind,
    string? PayeeName,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    int RetentionBasisPoints,
    int AdvanceBasisPoints,
    string? Notes,
    IReadOnlyList<CertificateLineInput> Lines,
    Guid? PayeePartyId = null,
    int TaxRateBasisPoints = 0);

public sealed record UpdateCertificateRequest(
    CertificateKind Kind,
    string? PayeeName,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    int RetentionBasisPoints,
    int AdvanceBasisPoints,
    string? Notes,
    IReadOnlyList<CertificateLineInput> Lines,
    Guid? PayeePartyId = null,
    int TaxRateBasisPoints = 0);

/// <summary>
/// مستخلصات العملاء. التحرير بصلاحية إدارة البيانات الأساسية، والترحيل بصلاحية ترحيل المستندات،
/// والقراءة بصلاحية عرض الحسابات. كل عملية تُسجَّل في سجل التدقيق.
/// </summary>
public interface ICertificateService
{
    Task<IReadOnlyList<CertificateSummary>> ListAsync(Guid? projectId = null, CertificateKind? kind = null, CancellationToken ct = default);
    Task<CertificateDetail> GetAsync(Guid certificateId, CancellationToken ct = default);
    Task<CertificateDetail> CreateAsync(CreateCertificateRequest request, CancellationToken ct = default);
    Task<CertificateDetail> UpdateAsync(Guid certificateId, UpdateCertificateRequest request, CancellationToken ct = default);
    Task<CertificateDetail> ApproveAsync(Guid certificateId, CancellationToken ct = default);
    Task<CertificateDetail> PostAsync(Guid certificateId, Guid operationId, CancellationToken ct = default);
}
