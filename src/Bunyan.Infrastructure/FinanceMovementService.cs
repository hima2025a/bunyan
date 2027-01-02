using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// الدفعات المقدمة والمحتجزات كحركات مستقلة: كل حركة مستند + قيد عبر PostingService.
/// الاتجاهات: ما ورد من العميل يزيد النقدية والتزامًا/أصلًا، وما دُفع للمقاول ينقص النقدية ويحرّك أصلًا/التزامًا.
/// </summary>
public sealed class FinanceMovementService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit,
    IPostingService posting) : IFinanceMovementService
{
    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<FinanceMovementView>> ListAsync(
        Guid? projectId = null, MovementType? type = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = from movement in db.FinanceMovements.AsNoTracking()
                    join project in db.Projects.AsNoTracking() on movement.ProjectId equals project.Id
                    where movement.CompanyId == CompanyId
                    orderby movement.MovementDate descending
                    select new { movement, project };

        if (projectId is { } id)
            query = query.Where(x => x.movement.ProjectId == id);
        if (type is { } movementType)
            query = query.Where(x => x.movement.Type == movementType);

        return (await query.ToListAsync(ct)).Select(x => new FinanceMovementView(
            x.movement.Id, x.movement.ProjectId, x.project.Code, x.project.Name,
            x.movement.Type, x.movement.PartyName, x.movement.MovementDate,
            x.movement.Amount, x.movement.Notes, x.movement.DocumentId)).ToList();
    }

    public async Task<IReadOnlyList<MovementBalance>> BalancesAsync(Guid? projectId = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = from movement in db.FinanceMovements.AsNoTracking()
                    join project in db.Projects.AsNoTracking() on movement.ProjectId equals project.Id
                    where movement.CompanyId == CompanyId
                    select new { movement, project };

        if (projectId is { } id)
            query = query.Where(x => x.movement.ProjectId == id);

        var rows = await query.ToListAsync(ct);
        return rows
            .GroupBy(x => new { x.movement.ProjectId, x.project.Code, x.movement.PartyName, x.movement.Type })
            .Select(g => new MovementBalance(g.Key.ProjectId, g.Key.Code, g.Key.PartyName, g.Key.Type,
                g.Sum(x => x.movement.Amount), g.Count()))
            .OrderBy(b => b.ProjectCode).ThenBy(b => b.PartyName)
            .ToList();
    }

    public Task<FinanceMovementView> CreateAsync(CreateMovementRequest request, Guid operationId, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CreateCoreAsync(request, operationId, ct), ct);

    private async Task<FinanceMovementView> CreateCoreAsync(CreateMovementRequest request, Guid operationId, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.PostDocuments);

        var project = await db.Projects.AsNoTracking()
            .SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Id == request.ProjectId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المشروع غير موجود.");
        if (project.Status == ProjectStatus.Closed)
            throw new BunyanException(BunyanError.ProjectClosed, "المشروع مغلق، لا تُسجَّل عليه حركة.");

        var problems = MovementRules.Check(request.Type, request.PartyName, request.Amount, request.ProjectId);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        var accounts = await EnsureAccountsAsync(ct);
        var lines = BuildLines(request, accounts, project.Id);

        var document = await posting.PostAsync(new PostingRequest(
            CompanyId, DocumentType(request.Type), request.MovementDate, operationId, project.Id, lines), ct);

        // إعادة إرسال نفس الطلب: الحركة موجودة للمستند نفسه، فلا تُسجَّل مرتين.
        if (await db.FinanceMovements.AsNoTracking()
                .SingleOrDefaultAsync(m => m.CompanyId == CompanyId && m.DocumentId == document.Id, ct) is { } existing)
            return new FinanceMovementView(existing.Id, existing.ProjectId, project.Code, project.Name, existing.Type,
                existing.PartyName, existing.MovementDate, existing.Amount, existing.Notes, existing.DocumentId);

        var movement = new FinanceMovement
        {
            CompanyId = CompanyId,
            ProjectId = project.Id,
            Type = request.Type,
            PartyName = request.PartyName.Trim(),
            MovementDate = request.MovementDate,
            Amount = request.Amount,
            Notes = request.Notes,
            DocumentId = document.Id,
            CreatedByUserId = session.UserId,
        };

        db.FinanceMovements.Add(movement);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.MovementCreated, "FinanceMovement", movement.Id,
            $"{request.Type} {movement.PartyName} بمبلغ {movement.Amount} على {project.Code}"), ct);

        return new FinanceMovementView(movement.Id, movement.ProjectId, project.Code, project.Name,
            movement.Type, movement.PartyName, movement.MovementDate, movement.Amount, movement.Notes, movement.DocumentId);
    }

    private static string DocumentType(MovementType type) => type switch
    {
        MovementType.ClientAdvanceReceived => "ADVREC",
        MovementType.PayeeAdvancePaid => "ADVPAY",
        MovementType.ClientRetentionReceived => "RETREC",
        _ => "RETPAY",
    };

    private static List<JournalLine> BuildLines(CreateMovementRequest request, AccountSet accounts, Guid projectId) => request.Type switch
    {
        MovementType.ClientAdvanceReceived =>
        [
            new JournalLine { AccountId = accounts.Bank, ProjectId = projectId, Debit = request.Amount },
            new JournalLine { AccountId = accounts.ClientAdvance, ProjectId = projectId, Credit = request.Amount },
        ],
        MovementType.PayeeAdvancePaid =>
        [
            new JournalLine { AccountId = accounts.PayeeAdvance, ProjectId = projectId, Debit = request.Amount },
            new JournalLine { AccountId = accounts.Bank, ProjectId = projectId, Credit = request.Amount },
        ],
        MovementType.ClientRetentionReceived =>
        [
            new JournalLine { AccountId = accounts.Bank, ProjectId = projectId, Debit = request.Amount },
            new JournalLine { AccountId = accounts.ClientRetention, ProjectId = projectId, Credit = request.Amount },
        ],
        _ =>
        [
            new JournalLine { AccountId = accounts.PayeeRetention, ProjectId = projectId, Debit = request.Amount },
            new JournalLine { AccountId = accounts.Bank, ProjectId = projectId, Credit = request.Amount },
        ],
    };

    private sealed record AccountSet(Guid Bank, Guid ClientAdvance, Guid ClientRetention, Guid PayeeAdvance, Guid PayeeRetention);

    private async Task<AccountSet> EnsureAccountsAsync(CancellationToken ct)
    {
        var codes = new[] { "1120", "2130", "1230", "1240", "2140" };
        var existing = await db.Accounts
            .Where(a => a.CompanyId == CompanyId && codes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, a => a.Id, ct);

        foreach (var (code, name) in new[]
                 {
                     ("1120", "بنك"), ("2130", "دفعات مقدمة من العملاء"), ("1230", "محتجز لدى العملاء"),
                     ("1240", "دفعات مقدمة للمقاولين"), ("2140", "محتجز مستحق للمقاولين"),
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

        return new AccountSet(existing["1120"], existing["2130"], existing["1230"], existing["1240"], existing["2140"]);
    }
}
