using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// الأرصدة الافتتاحية للأطراف كقيود متوازنة: الطرف على حسابه (مدينون للعميل، دائنون للمقاول)
/// والطرف المقابل من حساب أرصدة افتتاحية يختاره المستخدم. لا يُحفظ شيء قبل معاينة تُظهر القيد كاملًا.
/// </summary>
public sealed class PartyOpeningService(
    BunyanDbContext db, IUserContext session, IAuthorizer authorizer, IAuditLog audit, IPostingService posting)
    : IPartyOpeningService
{
    public const string DocType = "PartyOpening";
    private const string ReceivableCode = "1210";
    private const string PayableCode = "2110";

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "لا توجد شركة في الجلسة.");

    public async Task<PartyOpeningPreview> PreviewAsync(PostPartyOpeningRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);
        return (await BuildAsync(request, ct)).Preview;
    }

    public Task<PartyOpeningPreview> PostAsync(
        PostPartyOpeningRequest request, Guid operationId, CancellationToken ct = default) =>
        db.InTransactionAsync(() => PostCoreAsync(request, operationId, ct), ct);

    private async Task<PartyOpeningPreview> PostCoreAsync(
        PostPartyOpeningRequest request, Guid operationId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);

        var (preview, partyAccountId, counterAccountId) = await BuildAsync(request, ct);
        var customer = preview.Kind == PartyKind.Customer;

        var lines = new List<JournalLine>
        {
            new() { CompanyId = CompanyId, AccountId = partyAccountId,
                Debit = customer ? request.Amount : 0, Credit = customer ? 0 : request.Amount },
            new() { CompanyId = CompanyId, AccountId = counterAccountId,
                Debit = customer ? 0 : request.Amount, Credit = customer ? request.Amount : 0 },
        };

        var document = await posting.PostAsync(
            new PostingRequest(CompanyId, DocType, request.Date, operationId, null, lines), ct);

        // الربط المحفوظ: من استفاد من الرصيد وبأي مبلغ، مربوطًا بمستنده المرحّل.
        if (!await db.PartyOpenings.AnyAsync(o => o.CompanyId == CompanyId && o.DocumentId == document.Id, ct))
        {
            db.PartyOpenings.Add(new PartyOpening
            {
                CompanyId = CompanyId,
                PartyId = preview.PartyId,
                OpeningDate = request.Date,
                Amount = request.Amount,
                DocumentId = document.Id,
            });
            await db.SaveChangesAsync(ct);
        }

        await audit.RecordAsync(new AuditEvent(AuditAction.PartyOpeningPosted, "Party", preview.PartyId,
            $"رصيد افتتاحي {preview.Amount} — مستند {document.Year}/{document.Number}: {preview.Summary}"
            + (string.IsNullOrWhiteSpace(request.Notes) ? "" : $" — {request.Notes.Trim()}")), ct);

        return preview;
    }

    private async Task<(PartyOpeningPreview Preview, Guid PartyAccountId, Guid CounterAccountId)> BuildAsync(
        PostPartyOpeningRequest request, CancellationToken ct)
    {
        if (request.Amount <= 0)
            throw new BunyanException(BunyanError.InvalidRequest, "قيمة الرصيد الافتتاحي يجب أن تكون أكبر من صفر.");

        var party = await db.Parties.SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Id == request.PartyId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "الطرف غير موجود.");

        var counter = await db.Accounts.SingleOrDefaultAsync(
            a => a.CompanyId == CompanyId && a.Id == request.CounterAccountId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "حساب الأرصدة الافتتاحية غير موجود.");
        if (!counter.IsPostable)
            throw new BunyanException(BunyanError.InvalidRequest, "حساب الأرصدة الافتتاحية موقوف عن الترحيل.");

        var partyCode = party.Kind == PartyKind.Customer ? ReceivableCode : PayableCode;
        var partyAccount = await db.Accounts.SingleOrDefaultAsync(
            a => a.CompanyId == CompanyId && a.Code == partyCode, ct)
            ?? throw new BunyanException(BunyanError.InvalidRequest, party.Kind == PartyKind.Customer
                ? "لا يوجد حساب «مدينون» بكود 1210 في دليل الحسابات."
                : "لا يوجد حساب «دائنون» بكود 2110 في دليل الحسابات.");
        if (!partyAccount.IsPostable)
            throw new BunyanException(BunyanError.InvalidRequest, $"الحساب {partyAccount.Code} موقوف عن الترحيل.");
        if (partyAccount.Id == counter.Id)
            throw new BunyanException(BunyanError.InvalidRequest, "حساب الطرف وحساب الأرصدة الافتتاحية لا يكونان نفس الحساب.");

        var customer = party.Kind == PartyKind.Customer;

        var partyLine = new PartyOpeningLine(partyAccount.Code, partyAccount.Name,
            customer ? request.Amount : 0, customer ? 0 : request.Amount);
        var counterLine = new PartyOpeningLine(counter.Code, counter.Name,
            customer ? 0 : request.Amount, customer ? request.Amount : 0);

        var totalDebit = partyLine.Debit + counterLine.Debit;
        var totalCredit = partyLine.Credit + counterLine.Credit;
        if (totalDebit != totalCredit || totalDebit != request.Amount)
            throw new BunyanException(BunyanError.InvalidRequest, "القيد غير متوازن — لم يُحفظ شيء.");

        var summary = customer
            ? $"مدين {partyAccount.Code} {partyAccount.Name} / دائن {counter.Code} {counter.Name}"
            : $"مدين {counter.Code} {counter.Name} / دائن {partyAccount.Code} {partyAccount.Name}";

        var preview = new PartyOpeningPreview(party.Id, party.Code, party.Name, party.Kind, request.Date,
            request.Amount, [partyLine, counterLine], totalDebit, totalCredit, summary);

        return (preview, partyAccount.Id, counter.Id);
    }
}
