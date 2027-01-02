using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// الشيكات:
/// تسجيل وارد: شيكات برسم التحصيل (1160) مدين / مدينون (1210) دائن.
/// تسجيل صادر: دائنون (2110) مدين / شيكات صادرة (2120) دائن.
/// تحصيل وارد: بنك (1120) مدين / شيكات برسم التحصيل دائن.
/// صرف صادر: شيكات صادرة مدين / بنك دائن.
/// إرجاع وارد: مدينون مدين / شيكات برسم التحصيل دائن. إرجاع صادر: شيكات صادرة مدين / دائنون دائن.
/// </summary>
public sealed class ChequeService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit,
    IPostingService posting) : IChequeService
{
    public const string ReceivableCode = "1210";
    public const string PayableCode = "2110";
    public const string BankCode = "1120";
    public const string ChequesInCollectionCode = "1160";
    public const string ChequesIssuedCode = "2120";

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<ChequeView>> ListAsync(ChequeKind? kind = null, ChequeStatus? status = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = from cheque in db.Cheques.AsNoTracking()
                    join project in db.Projects.AsNoTracking() on cheque.ProjectId equals project.Id into projects
                    from project in projects.DefaultIfEmpty()
                    where cheque.CompanyId == CompanyId
                    orderby cheque.DueDate
                    select new { cheque, project };

        if (kind is { } chequeKind)
            query = query.Where(x => x.cheque.Kind == chequeKind);
        if (status is { } chequeStatus)
            query = query.Where(x => x.cheque.Status == chequeStatus);

        return (await query.ToListAsync(ct)).Select(x => new ChequeView(
            x.cheque.Id, x.cheque.Kind, x.cheque.Status, x.cheque.PartyName, x.cheque.ChequeNumber,
            x.cheque.BankName, x.cheque.DueDate, x.cheque.Amount, x.cheque.ProjectId, x.project?.Code,
            x.cheque.RegisterDocumentId, x.cheque.SettleDocumentId)).ToList();
    }

    public Task<ChequeView> RegisterAsync(RegisterChequeRequest request, Guid operationId, CancellationToken ct = default) =>
        db.InTransactionAsync(() => RegisterCoreAsync(request, operationId, ct), ct);

    private async Task<ChequeView> RegisterCoreAsync(RegisterChequeRequest request, Guid operationId, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.PostDocuments);

        var problems = ChequeRules.Check(request.PartyName, request.ChequeNumber, request.BankName, request.Amount, request.DueDate);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        if (request.ProjectId is { } projectId)
        {
            var project = await db.Projects.AsNoTracking()
                .SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Id == projectId, ct)
                ?? throw new BunyanException(BunyanError.NotFound, "المشروع غير موجود.");
            if (project.Status == ProjectStatus.Closed)
                throw new BunyanException(BunyanError.ProjectClosed, "المشروع مغلق، لا تُسجَّل عليه شيكات.");
        }

        var accounts = await EnsureAccountsAsync(ct);
        var lines = request.Kind == ChequeKind.Received
            ? new List<JournalLine>
            {
                new() { CompanyId = CompanyId, AccountId = accounts.ChequesInCollection, ProjectId = request.ProjectId, Debit = request.Amount },
                new() { CompanyId = CompanyId, AccountId = accounts.Receivable, ProjectId = request.ProjectId, Credit = request.Amount },
            }
            : new List<JournalLine>
            {
                new() { CompanyId = CompanyId, AccountId = accounts.Payable, ProjectId = request.ProjectId, Debit = request.Amount },
                new() { CompanyId = CompanyId, AccountId = accounts.ChequesIssued, ProjectId = request.ProjectId, Credit = request.Amount },
            };

        var document = await posting.PostAsync(new PostingRequest(
            CompanyId, request.Kind == ChequeKind.Received ? "CHQREC" : "CHQISS",
            request.DueDate, operationId, request.ProjectId, lines), ct);

        // إعادة إرسال نفس الطلب: الشيك مسجّل للمستند نفسه، فلا يُسجَّل مرتين.
        if (await db.Cheques.AsNoTracking()
                .SingleOrDefaultAsync(c => c.CompanyId == CompanyId && c.RegisterDocumentId == document.Id, ct) is { } existing)
            return ToView(existing, null);

        var cheque = new Cheque
        {
            CompanyId = CompanyId,
            Kind = request.Kind,
            PartyName = request.PartyName.Trim(),
            ChequeNumber = request.ChequeNumber.Trim(),
            BankName = request.BankName.Trim(),
            DueDate = request.DueDate,
            Amount = request.Amount,
            ProjectId = request.ProjectId,
            Notes = request.Notes,
            RegisterDocumentId = document.Id,
            CreatedByUserId = session.UserId,
        };

        db.Cheques.Add(cheque);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.ChequeRegistered, "Cheque", cheque.Id,
            $"{cheque.Kind} {cheque.ChequeNumber} على {cheque.PartyName} بمبلغ {cheque.Amount}"), ct);

        return ToView(cheque, null);
    }

    public Task<ChequeView> CollectAsync(Guid chequeId, Guid operationId, CancellationToken ct = default) =>
        SettleAsync(chequeId, operationId, ChequeStatus.Collected, ct);

    public Task<ChequeView> BounceAsync(Guid chequeId, Guid operationId, CancellationToken ct = default) =>
        SettleAsync(chequeId, operationId, ChequeStatus.Bounced, ct);

    public Task<ChequeView> CancelAsync(Guid chequeId, Guid operationId, CancellationToken ct = default) =>
        SettleAsync(chequeId, operationId, ChequeStatus.Cancelled, ct);

    private Task<ChequeView> SettleAsync(Guid chequeId, Guid operationId, ChequeStatus target, CancellationToken ct) =>
        db.InTransactionAsync(() => SettleCoreAsync(chequeId, operationId, target, ct), ct);

    private async Task<ChequeView> SettleCoreAsync(Guid chequeId, Guid operationId, ChequeStatus target, CancellationToken ct)
{
        authorizer.Ensure(Permission.PostDocuments);

        var cheque = await db.Cheques
            .SingleOrDefaultAsync(c => c.CompanyId == CompanyId && c.Id == chequeId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "الشيك غير موجود.");

        if (!ChequeRules.CanSettle(cheque.Status))
            throw new BunyanException(BunyanError.DuplicateOperation, "الشيك ليس في حالة تسمح بهذه الخطوة.");

        var accounts = await EnsureAccountsAsync(ct);
        var lines = (cheque.Kind, target) switch
        {
            (ChequeKind.Received, ChequeStatus.Collected) => new List<JournalLine>
            {
                new() { CompanyId = CompanyId, AccountId = accounts.Bank, ProjectId = cheque.ProjectId, Debit = cheque.Amount },
                new() { CompanyId = CompanyId, AccountId = accounts.ChequesInCollection, ProjectId = cheque.ProjectId, Credit = cheque.Amount },
            },
            (ChequeKind.Received, _) => new List<JournalLine>
            {
                new() { CompanyId = CompanyId, AccountId = accounts.Receivable, ProjectId = cheque.ProjectId, Debit = cheque.Amount },
                new() { CompanyId = CompanyId, AccountId = accounts.ChequesInCollection, ProjectId = cheque.ProjectId, Credit = cheque.Amount },
            },
            (ChequeKind.Issued, ChequeStatus.Collected) => new List<JournalLine>
            {
                new() { CompanyId = CompanyId, AccountId = accounts.ChequesIssued, ProjectId = cheque.ProjectId, Debit = cheque.Amount },
                new() { CompanyId = CompanyId, AccountId = accounts.Bank, ProjectId = cheque.ProjectId, Credit = cheque.Amount },
            },
            _ => new List<JournalLine>
            {
                new() { CompanyId = CompanyId, AccountId = accounts.ChequesIssued, ProjectId = cheque.ProjectId, Debit = cheque.Amount },
                new() { CompanyId = CompanyId, AccountId = accounts.Payable, ProjectId = cheque.ProjectId, Credit = cheque.Amount },
            },
        };

        var document = await posting.PostAsync(new PostingRequest(
            CompanyId, $"CHQ{target.ToString().ToUpperInvariant()}", cheque.DueDate,
            PostingKeys.Once("cheque-settle", cheque.Id), cheque.ProjectId, lines), ct);

        cheque.Status = target;
        cheque.SettleDocumentId = document.Id;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.ChequeSettled, "Cheque", cheque.Id,
            $"{cheque.ChequeNumber}: {target}"), ct);

        return ToView(cheque, null);
    }

    public async Task<IReadOnlyList<ChequeTotalsView>> TotalsAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var rows = await db.Cheques.AsNoTracking()
            .Where(c => c.CompanyId == CompanyId)
            .Select(c => new { c.Kind, c.Status, c.Amount })
            .ToListAsync(ct);

        return rows.GroupBy(r => new { r.Kind, r.Status })
            .Select(g => new ChequeTotalsView(g.Key.Kind, g.Key.Status, g.Sum(x => x.Amount), g.Count()))
            .OrderBy(t => t.Kind).ThenBy(t => t.Status)
            .ToList();
    }

    private static ChequeView ToView(Cheque cheque, string? projectCode) => new(
        cheque.Id, cheque.Kind, cheque.Status, cheque.PartyName, cheque.ChequeNumber, cheque.BankName,
        cheque.DueDate, cheque.Amount, cheque.ProjectId, projectCode, cheque.RegisterDocumentId, cheque.SettleDocumentId);

    private async Task<(Guid Receivable, Guid Payable, Guid Bank, Guid ChequesInCollection, Guid ChequesIssued)> EnsureAccountsAsync(CancellationToken ct)
    {
        var codes = new[] { ReceivableCode, PayableCode, BankCode, ChequesInCollectionCode, ChequesIssuedCode };
        var existing = await db.Accounts
            .Where(a => a.CompanyId == CompanyId && codes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, a => a.Id, ct);

        foreach (var (code, name) in new[]
                 {
                     (ReceivableCode, "مدينون"), (PayableCode, "دائنون"), (BankCode, "بنك"),
                     (ChequesInCollectionCode, "شيكات برسم التحصيل"), (ChequesIssuedCode, "شيكات صادرة"),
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

        return (existing[ReceivableCode], existing[PayableCode], existing[BankCode],
            existing[ChequesInCollectionCode], existing[ChequesIssuedCode]);
    }
}
