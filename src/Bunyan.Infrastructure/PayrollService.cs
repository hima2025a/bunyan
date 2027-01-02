using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// الرواتب: مسير شهري واحد لكل شهر. الترحيل يمر عبر PostingService:
/// أجور العمالة (5130) مدين بإجمالي كل سطر على مشروعه أو على الإداري = أجور مستحقة (2160) بالصافي + استقطاعات (2170).
/// </summary>
public sealed class PayrollService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit,
    IPostingService posting) : IPayrollService
{
    public const string LabourCostAccountCode = "5130";
    public const string NetPayableAccountCode = "2160";
    public const string DeductionsAccountCode = "2170";

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<EmployeeView>> EmployeesAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);
        return await db.Employees.AsNoTracking()
            .Where(e => e.CompanyId == CompanyId)
            .OrderBy(e => e.Code)
            .Select(e => new EmployeeView(e.Id, e.Code, e.Name, e.Job, e.MonthlySalary, e.IsActive))
            .ToListAsync(ct);
    }

    public Task<EmployeeView> CreateEmployeeAsync(CreateEmployeeRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CreateEmployeeCoreAsync(request, ct), ct);

    private async Task<EmployeeView> CreateEmployeeCoreAsync(CreateEmployeeRequest request, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ManageMasterData);

        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name))
            throw new BunyanException(BunyanError.InvalidRequest, "كود العامل واسمه مطلوبان.");
        if (request.MonthlySalary < 0)
            throw new BunyanException(BunyanError.InvalidRequest, "الأجر الشهري لا يكون سالبًا.");

        var code = request.Code.Trim();
        if (await db.Employees.AnyAsync(e => e.CompanyId == CompanyId && e.Code == code, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "يوجد عامل بنفس الكود.");

        var employee = new Employee
        {
            CompanyId = CompanyId, Code = code, Name = request.Name.Trim(),
            Job = (request.Job ?? "").Trim(), MonthlySalary = request.MonthlySalary,
        };

        db.Employees.Add(employee);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.EmployeeCreated, "Employee", employee.Id,
            $"{employee.Code} — {employee.Name}"), ct);

        return new EmployeeView(employee.Id, employee.Code, employee.Name, employee.Job, employee.MonthlySalary, employee.IsActive);
    }

    public async Task<IReadOnlyList<PayrollRunSummary>> RunsAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var runs = await db.PayrollRuns.AsNoTracking()
            .Where(r => r.CompanyId == CompanyId)
            .OrderByDescending(r => r.Year).ThenByDescending(r => r.Month)
            .ToListAsync(ct);

        var counts = await db.PayrollLines.AsNoTracking()
            .Where(l => l.CompanyId == CompanyId)
            .GroupBy(l => l.PayrollRunId)
            .Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);

        return runs.Select(r => new PayrollRunSummary(r.Id, r.Year, r.Month, r.Status,
            r.GrossTotal, r.DeductionsTotal, r.NetTotal, counts.GetValueOrDefault(r.Id), r.DocumentId)).ToList();
    }

    public async Task<PayrollRunDetail> GetAsync(Guid runId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);
        var run = await db.PayrollRuns.AsNoTracking().Include(r => r.Lines)
            .SingleOrDefaultAsync(r => r.CompanyId == CompanyId && r.Id == runId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المسير غير موجود.");
        return await ToDetailAsync(run, ct);
    }

    public Task<PayrollRunDetail> CreateRunAsync(CreatePayrollRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CreateRunCoreAsync(request, ct), ct);

    private async Task<PayrollRunDetail> CreateRunCoreAsync(CreatePayrollRequest request, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ManageMasterData);

        if (await db.PayrollRuns.AnyAsync(r => r.CompanyId == CompanyId && r.Year == request.Year && r.Month == request.Month, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "يوجد مسير لنفس الشهر.");

        var employees = await db.Employees.AsNoTracking()
            .Where(e => e.CompanyId == CompanyId)
            .ToDictionaryAsync(e => e.Id, ct);

        var lines = request.Lines.Select((input, index) =>
        {
            if (!employees.TryGetValue(input.EmployeeId, out var employee))
                throw new BunyanException(BunyanError.NotFound, "عامل غير موجود في المسير.");
            var (gross, net) = PayrollRules.Line(employee.MonthlySalary, input.Allowances, input.Deductions);
            return new PayrollLine
            {
                CompanyId = CompanyId,
                EmployeeId = employee.Id,
                ProjectId = input.ProjectId,
                SortOrder = index + 1,
                BaseSalary = employee.MonthlySalary,
                Allowances = input.Allowances,
                Deductions = input.Deductions,
                Gross = gross,
                Net = net,
            };
        }).ToList();

        var problems = PayrollRules.CheckRun(request.Year, request.Month, lines);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        var run = new PayrollRun
        {
            CompanyId = CompanyId,
            Year = request.Year,
            Month = request.Month,
            Notes = request.Notes,
            GrossTotal = lines.Sum(l => l.Gross),
            DeductionsTotal = lines.Sum(l => l.Deductions),
            NetTotal = lines.Sum(l => l.Net),
            Lines = lines,
            CreatedByUserId = session.UserId,
        };

        db.PayrollRuns.Add(run);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.PayrollRunCreated, "PayrollRun", run.Id,
            $"مسير {run.Year}/{run.Month} بصافي {run.NetTotal}"), ct);

        return await ToDetailAsync(run, ct);
    }

    public Task<PayrollRunDetail> PostAsync(Guid runId, Guid operationId, CancellationToken ct = default) =>
        db.InTransactionAsync(() => PostCoreAsync(runId, operationId, ct), ct);

    private async Task<PayrollRunDetail> PostCoreAsync(Guid runId, Guid operationId, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.PostDocuments);

        var run = await db.PayrollRuns.Include(r => r.Lines)
            .SingleOrDefaultAsync(r => r.CompanyId == CompanyId && r.Id == runId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المسير غير موجود.");

        if (run.Status == PayrollStatus.Posted)
            throw new BunyanException(BunyanError.DuplicateOperation, "المسير مُرحَّل بالفعل.");
        if (run.Lines.Count == 0)
            throw new BunyanException(BunyanError.InvalidRequest, "المسير بلا سطور.");

        var accounts = await EnsureAccountsAsync(ct);
        var lines = new List<JournalLine>();

        // مدين: إجمالي الأجور لكل مشروع على حدة، وما لا مشروع له يُحمَّل إداريًا (بلا مشروع).
        foreach (var group in run.Lines.GroupBy(l => l.ProjectId))
            lines.Add(new JournalLine
            {
                CompanyId = CompanyId, AccountId = accounts.LabourCost, ProjectId = group.Key,
                Debit = group.Sum(l => l.Gross),
            });

        if (run.NetTotal > 0)
            lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.NetPayable, Credit = run.NetTotal });
        if (run.DeductionsTotal > 0)
            lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.Deductions, Credit = run.DeductionsTotal });

        var postingDate = new DateOnly(run.Year, run.Month, DateTime.DaysInMonth(run.Year, run.Month));
        var document = await posting.PostAsync(new PostingRequest(
            CompanyId, "PAYROLL", postingDate, PostingKeys.Once("payroll-post", run.Id), null, lines), ct);

        run.Status = PayrollStatus.Posted;
        run.DocumentId = document.Id;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.PayrollRunPosted, "PayrollRun", run.Id,
            $"ترحيل مسير {run.Year}/{run.Month} بإجمالي {run.GrossTotal} مستند {document.Number}"), ct);

        return await ToDetailAsync(run, ct);
    }

    private async Task<PayrollRunDetail> ToDetailAsync(PayrollRun run, CancellationToken ct)
    {
        var employees = await db.Employees.AsNoTracking()
            .Where(e => e.CompanyId == CompanyId)
            .ToDictionaryAsync(e => e.Id, ct);
        var projects = await db.Projects.AsNoTracking()
            .Where(p => p.CompanyId == CompanyId)
            .ToDictionaryAsync(p => p.Id, p => p.Code, ct);

        return new PayrollRunDetail(run.Id, run.Year, run.Month, run.Status,
            run.GrossTotal, run.DeductionsTotal, run.NetTotal, run.Notes, run.DocumentId,
            run.Lines.OrderBy(l => l.SortOrder).Select(l => new PayrollLineView(
                l.Id, l.EmployeeId, employees.TryGetValue(l.EmployeeId, out var e) ? e.Name : "",
                l.ProjectId, l.ProjectId is { } id && projects.TryGetValue(id, out var code) ? code : null,
                l.BaseSalary, l.Allowances, l.Deductions, l.Gross, l.Net)).ToList());
    }

    private async Task<(Guid LabourCost, Guid NetPayable, Guid Deductions)> EnsureAccountsAsync(CancellationToken ct)
    {
        var codes = new[] { LabourCostAccountCode, NetPayableAccountCode, DeductionsAccountCode };
        var existing = await db.Accounts
            .Where(a => a.CompanyId == CompanyId && codes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, a => a.Id, ct);

        foreach (var (code, name) in new[]
                 {
                     (LabourCostAccountCode, "أجور عمالة"),
                     (NetPayableAccountCode, "أجور مستحقة"),
                     (DeductionsAccountCode, "استقطاعات أجور"),
                 })
        {
            if (!existing.ContainsKey(code))
            {
                var account = new Account { CompanyId = CompanyId, Code = code, Name = name };
                db.Accounts.Add(account);
                await db.SaveChangesAsync(ct);
                existing[code] = account.Id;
            }
        }

        return (existing[LabourCostAccountCode], existing[NetPayableAccountCode], existing[DeductionsAccountCode]);
    }
}
