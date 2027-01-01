using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record ChequeView(
    Guid Id, ChequeKind Kind, ChequeStatus Status, string PartyName, string ChequeNumber, string BankName,
    DateOnly DueDate, long Amount, Guid? ProjectId, string? ProjectCode, Guid RegisterDocumentId, Guid? SettleDocumentId);

public sealed record RegisterChequeRequest(
    ChequeKind Kind, string PartyName, string ChequeNumber, string BankName, DateOnly DueDate,
    long Amount, Guid? ProjectId, string? Notes);

public sealed record ChequeTotalsView(ChequeKind Kind, ChequeStatus Status, long Total, int Count);

/// <summary>الشيكات: تسجيل ثم تحصيل أو إرجاع أو إلغاء، وكل خطوة قيد مستقل.</summary>
public interface IChequeService
{
    Task<IReadOnlyList<ChequeView>> ListAsync(ChequeKind? kind = null, ChequeStatus? status = null, CancellationToken ct = default);
    Task<ChequeView> RegisterAsync(RegisterChequeRequest request, Guid operationId, CancellationToken ct = default);
    Task<ChequeView> CollectAsync(Guid chequeId, Guid operationId, CancellationToken ct = default);
    Task<ChequeView> BounceAsync(Guid chequeId, Guid operationId, CancellationToken ct = default);
    Task<ChequeView> CancelAsync(Guid chequeId, Guid operationId, CancellationToken ct = default);
    Task<IReadOnlyList<ChequeTotalsView>> TotalsAsync(CancellationToken ct = default);
}
