using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record EmployeeView(Guid Id, string Code, string Name, string Job, long MonthlySalary, bool IsActive);

public sealed record CreateEmployeeRequest(string Code, string Name, string Job, long MonthlySalary);

public sealed record PayrollLineInput(Guid EmployeeId, Guid? ProjectId, long Allowances, long Deductions);

public sealed record PayrollLineView(
    Guid Id, Guid EmployeeId, string EmployeeName, Guid? ProjectId, string? ProjectCode,
    long BaseSalary, long Allowances, long Deductions, long Gross, long Net);

public sealed record PayrollRunSummary(
    Guid Id, int Year, int Month, PayrollStatus Status, long GrossTotal, long DeductionsTotal,
    long NetTotal, int LineCount, Guid? DocumentId);

public sealed record PayrollRunDetail(
    Guid Id, int Year, int Month, PayrollStatus Status, long GrossTotal, long DeductionsTotal,
    long NetTotal, string? Notes, Guid? DocumentId, IReadOnlyList<PayrollLineView> Lines);

public sealed record CreatePayrollRequest(int Year, int Month, string? Notes, IReadOnlyList<PayrollLineInput> Lines);

/// <summary>الرواتب: موظفون ومسير شهري. التحرير بصلاحية إدارة البيانات الأساسية، والترحيل بترحيل المستندات.</summary>
public interface IPayrollService
{
    Task<IReadOnlyList<EmployeeView>> EmployeesAsync(CancellationToken ct = default);
    Task<EmployeeView> CreateEmployeeAsync(CreateEmployeeRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<PayrollRunSummary>> RunsAsync(CancellationToken ct = default);
    Task<PayrollRunDetail> GetAsync(Guid runId, CancellationToken ct = default);
    Task<PayrollRunDetail> CreateRunAsync(CreatePayrollRequest request, CancellationToken ct = default);
    Task<PayrollRunDetail> PostAsync(Guid runId, Guid operationId, CancellationToken ct = default);
}
