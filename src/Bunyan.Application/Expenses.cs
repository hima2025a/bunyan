using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record ExpenseView(
    Guid Id, Guid? ProjectId, string? ProjectCode, ExpenseCategory Category, DateOnly ExpenseDate,
    string Description, long Amount, PaymentMethod Method, string? Reference, Guid DocumentId);

public sealed record CreateExpenseRequest(
    Guid? ProjectId, ExpenseCategory Category, DateOnly ExpenseDate, string Description, long Amount,
    PaymentMethod Method, string? Reference, string? Notes);

public sealed record ExpenseTotalView(ExpenseCategory Category, long Total, int Count);

/// <summary>المصروفات والنثريات: إنشاء بصلاحية ترحيل المستندات، وقراءة بعرض الحسابات.</summary>
public interface IExpenseService
{
    Task<IReadOnlyList<ExpenseView>> ListAsync(Guid? projectId = null, CancellationToken ct = default);
    Task<ExpenseView> CreateAsync(CreateExpenseRequest request, Guid operationId, CancellationToken ct = default);
    Task<IReadOnlyList<ExpenseTotalView>> TotalsAsync(Guid? projectId = null, CancellationToken ct = default);
}
