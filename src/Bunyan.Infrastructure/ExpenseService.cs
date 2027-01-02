using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// المصروفات: تُقيَّد على حساب تصنيفها مدينًا، ونقدية أو بنك دائنًا.
/// النثريات هي المصروفات النقدية نفسها؛ لا حساب عهدة منفصل في هذه المرحلة.
/// </summary>
public sealed class ExpenseService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit,
    IPostingService posting) : IExpenseService
{
    private const string CashAccountCode = "1110";
    private const string BankAccountCode = "1120";

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<ExpenseView>> ListAsync(Guid? projectId = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = from expense in db.Expenses.AsNoTracking()
                    join project in db.Projects.AsNoTracking() on expense.ProjectId equals project.Id into projects
                    from project in projects.DefaultIfEmpty()
                    where expense.CompanyId == CompanyId
                    orderby expense.ExpenseDate descending
                    select new { expense, project };

        if (projectId is { } id)
            query = query.Where(x => x.expense.ProjectId == id);

        return (await query.ToListAsync(ct)).Select(x => new ExpenseView(
            x.expense.Id, x.expense.ProjectId, x.project?.Code, x.expense.Category, x.expense.ExpenseDate,
            x.expense.Description, x.expense.Amount, x.expense.Method, x.expense.Reference, x.expense.DocumentId)).ToList();
    }

    public async Task<IReadOnlyList<ExpenseTotalView>> TotalsAsync(Guid? projectId = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = db.Expenses.AsNoTracking().Where(e => e.CompanyId == CompanyId);
        if (projectId is { } id)
            query = query.Where(e => e.ProjectId == id);

        return (await query.ToListAsync(ct))
            .GroupBy(e => e.Category)
            .Select(g => new ExpenseTotalView(g.Key, g.Sum(e => e.Amount), g.Count()))
            .OrderBy(t => t.Category)
            .ToList();
    }

    public Task<ExpenseView> CreateAsync(CreateExpenseRequest request, Guid operationId, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CreateCoreAsync(request, operationId, ct), ct);

    private async Task<ExpenseView> CreateCoreAsync(CreateExpenseRequest request, Guid operationId, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.PostDocuments);

        var problems = ExpenseRules.Check(request.Description, request.Amount, request.ExpenseDate);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        if (request.ProjectId is { } projectId)
        {
            var project = await db.Projects.AsNoTracking()
                .SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Id == projectId, ct)
                ?? throw new BunyanException(BunyanError.NotFound, "المشروع غير موجود.");
            if (project.Status == ProjectStatus.Closed)
                throw new BunyanException(BunyanError.ProjectClosed, "المشروع مغلق، لا تُسجَّل عليه مصروفات.");
        }

        var accounts = await EnsureAccountsAsync(request.Category, ct);
        var credit = request.Method == PaymentMethod.Cash ? accounts.Cash : accounts.Bank;
        var lines = new List<JournalLine>
        {
            new() { CompanyId = CompanyId, AccountId = accounts.Expense, ProjectId = request.ProjectId, Debit = request.Amount },
            new() { CompanyId = CompanyId, AccountId = credit, ProjectId = request.ProjectId, Credit = request.Amount },
        };

        var document = await posting.PostAsync(new PostingRequest(
            CompanyId, request.Method == PaymentMethod.Cash ? "EXPCASH" : "EXPBANK",
            request.ExpenseDate, operationId, request.ProjectId, lines), ct);

        // إعادة إرسال نفس الطلب: المصروف موجود للمستند نفسه، فلا يُسجَّل مرتين.
        if (await db.Expenses.AsNoTracking()
                .SingleOrDefaultAsync(e => e.CompanyId == CompanyId && e.DocumentId == document.Id, ct) is { } existing)
            return new ExpenseView(existing.Id, existing.ProjectId, null, existing.Category, existing.ExpenseDate,
                existing.Description, existing.Amount, existing.Method, existing.Reference, existing.DocumentId);

        var expense = new Expense
        {
            CompanyId = CompanyId,
            ProjectId = request.ProjectId,
            Category = request.Category,
            ExpenseDate = request.ExpenseDate,
            Description = request.Description.Trim(),
            Amount = request.Amount,
            Method = request.Method,
            Reference = request.Reference,
            Notes = request.Notes,
            DocumentId = document.Id,
            CreatedByUserId = session.UserId,
        };

        db.Expenses.Add(expense);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.ExpenseCreated, "Expense", expense.Id,
            $"{expense.Description} بمبلغ {expense.Amount} ({expense.Category})"), ct);

        return new ExpenseView(expense.Id, expense.ProjectId, null, expense.Category, expense.ExpenseDate,
            expense.Description, expense.Amount, expense.Method, expense.Reference, expense.DocumentId);
    }

    private async Task<(Guid Expense, Guid Cash, Guid Bank)> EnsureAccountsAsync(ExpenseCategory category, CancellationToken ct)
    {
        var expenseCode = ExpenseRules.AccountCode(category);
        var codes = new[] { expenseCode, CashAccountCode, BankAccountCode };
        var existing = await db.Accounts
            .Where(a => a.CompanyId == CompanyId && codes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, a => a.Id, ct);

        foreach (var (code, name) in new[]
                 {
                     (expenseCode, ExpenseRules.AccountName(category)),
                     (CashAccountCode, "نقدية"),
                     (BankAccountCode, "بنك"),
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

        return (existing[expenseCode], existing[CashAccountCode], existing[BankAccountCode]);
    }
}
