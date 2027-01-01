using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record PaymentView(
    Guid Id, string PartyName, Guid? ProjectId, string? ProjectCode, DateOnly PaymentDate,
    long Amount, PaymentMethod Method, string? Reference, Guid DocumentId);

public sealed record PaymentAllocationInput(Guid DocumentId, PaymentDocumentKind Kind, long Amount);

public sealed record CreatePaymentRequest(
    string PartyName, Guid? ProjectId, DateOnly PaymentDate, long Amount, PaymentMethod Method,
    string? Reference, string? Notes,
    IReadOnlyList<PaymentAllocationInput>? Allocations = null);

/// <summary>تخصيص قائم على دفعة، لعرضه وتعديله أو فكّه.</summary>
public sealed record PaymentAllocationView(
    Guid Id, Guid PaymentId, Guid DocumentId, PaymentDocumentKind Kind,
    string Reference, long Amount, long DocumentTotal, long DocumentAllocatedTotal);

/// <summary>مستند مفتوح على جهة: إجماليه، والمخصص له من دفعات، والمتبقي.</summary>
public sealed record OpenDocumentView(
    Guid DocumentId, PaymentDocumentKind Kind, string Reference, DateOnly Date,
    long Total, long Allocated, long Remaining);

/// <summary>رصيد جهة: ما استحق لها من مشتريات ومستخلصات، وما دُفع، والباقي، والمحتجز المحتفظ به.</summary>
public sealed record PayeeBalanceView(
    string PartyName, long Purchases, long CertificatesNet, long Paid, long Outstanding, long RetentionHeld);

/// <summary>المدفوعات وأرصدة الموردين والمقاولين.</summary>
public interface IPaymentService
{
    Task<IReadOnlyList<PaymentView>> ListAsync(string? partyName = null, CancellationToken ct = default);
    Task<PaymentView> CreateAsync(CreatePaymentRequest request, Guid operationId, CancellationToken ct = default);
    Task<IReadOnlyList<PayeeBalanceView>> BalancesAsync(CancellationToken ct = default);

    Task<IReadOnlyList<PaymentAllocationView>> AllocationsAsync(Guid paymentId, CancellationToken ct = default);

    /// <summary>تعديل مبلغ تخصيص قائم، مع التحقق من ألا يتجاوز المتبقي على المستند.</summary>
    Task<PaymentAllocationView> UpdateAllocationAsync(Guid allocationId, long amount, CancellationToken ct = default);

    /// <summary>فك التخصيص (إرجاع المبلغ إلى غير مخصَّص) دون المساس بالدفعة نفسها.</summary>
    Task ReleaseAllocationAsync(Guid allocationId, CancellationToken ct = default);

    /// <summary>كشف حساب مورد/مقاول بالاسم: المستندات المرحّلة (دائن) والمدفوعات (مدين) برصيد جارٍ.</summary>
    Task<IReadOnlyList<PartyStatementLine>> StatementAsync(string partyName, CancellationToken ct = default);

    /// <summary>المستندات المرحّلة المفتوحة على جهة (مستخلصات مقاول ومشتريات) وما تبقّى عليها.</summary>
    Task<IReadOnlyList<OpenDocumentView>> OpenDocumentsAsync(string partyName, CancellationToken ct = default);
}
