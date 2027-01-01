using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record PaymentView(
    Guid Id, string PartyName, Guid? ProjectId, string? ProjectCode, DateOnly PaymentDate,
    long Amount, PaymentMethod Method, string? Reference, Guid DocumentId);

public sealed record CreatePaymentRequest(
    string PartyName, Guid? ProjectId, DateOnly PaymentDate, long Amount, PaymentMethod Method,
    string? Reference, string? Notes);

/// <summary>رصيد جهة: ما استحق لها من مشتريات ومستخلصات، وما دُفع، والباقي، والمحتجز المحتفظ به.</summary>
public sealed record PayeeBalanceView(
    string PartyName, long Purchases, long CertificatesNet, long Paid, long Outstanding, long RetentionHeld);

/// <summary>المدفوعات وأرصدة الموردين والمقاولين.</summary>
public interface IPaymentService
{
    Task<IReadOnlyList<PaymentView>> ListAsync(string? partyName = null, CancellationToken ct = default);
    Task<PaymentView> CreateAsync(CreatePaymentRequest request, Guid operationId, CancellationToken ct = default);
    Task<IReadOnlyList<PayeeBalanceView>> BalancesAsync(CancellationToken ct = default);
}
