using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// دليل العملاء والمقاولين. القراءة متاحة لمن يرى الحسابات، والكتابة تحتاج إدارة البيانات الأساسية،
/// وكل تعديل يُسجَّل في سجل التدقيق.
/// </summary>
public sealed class PartyService(BunyanDbContext db, IUserContext session, IAuthorizer authorizer, IAuditLog audit)
    : IPartyService
{
    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "لا توجد شركة في الجلسة.");

    public async Task<IReadOnlyList<PartyView>> ListAsync(PartyKind? kind = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = db.Parties.Where(p => p.CompanyId == CompanyId);
        if (kind is { } wanted)
            query = query.Where(p => p.Kind == wanted);

        return await query
            .OrderBy(p => p.Kind).ThenBy(p => p.Code)
            .Select(p => new PartyView(p.Id, p.Kind, p.Code, p.Name, p.Phone, p.TaxNumber, p.Address, p.IsActive))
            .ToListAsync(ct);
    }

    public async Task<PartyView> CreateAsync(SavePartyRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);
        Validate(request);

        var code = request.Code.Trim();
        if (await db.Parties.AnyAsync(p => p.CompanyId == CompanyId && p.Kind == request.Kind && p.Code == code, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "يوجد طرف بنفس الكود في نفس النوع.");

        var party = new Party
        {
            CompanyId = CompanyId,
            Kind = request.Kind,
            Code = code,
            Name = request.Name.Trim(),
            Phone = Clean(request.Phone),
            TaxNumber = Clean(request.TaxNumber),
            Address = Clean(request.Address),
        };

        db.Parties.Add(party);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.PartyCreated, "Party", party.Id,
            $"{KindName(party.Kind)} {party.Code} — {party.Name}"), ct);

        return View(party);
    }

    public async Task<PartyView> UpdateAsync(Guid partyId, SavePartyRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);
        Validate(request);

        var party = await FindAsync(partyId, ct);
        var code = request.Code.Trim();
        if (await db.Parties.AnyAsync(p => p.CompanyId == CompanyId && p.Kind == request.Kind
                                           && p.Code == code && p.Id != partyId, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "يوجد طرف بنفس الكود في نفس النوع.");

        party.Kind = request.Kind;
        party.Code = code;
        party.Name = request.Name.Trim();
        party.Phone = Clean(request.Phone);
        party.TaxNumber = Clean(request.TaxNumber);
        party.Address = Clean(request.Address);

        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.PartyUpdated, "Party", party.Id,
            $"{KindName(party.Kind)} {party.Code} — {party.Name}"), ct);

        return View(party);
    }

    public async Task<PartyView> SetActiveAsync(Guid partyId, bool active, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);

        var party = await FindAsync(partyId, ct);
        party.IsActive = active;
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.PartyUpdated, "Party", party.Id,
            $"{KindName(party.Kind)} {party.Code}: {(active ? "تنشيط" : "إيقاف")}"), ct);

        return View(party);
    }

    private async Task<Party> FindAsync(Guid partyId, CancellationToken ct) =>
        await db.Parties.SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Id == partyId, ct)
        ?? throw new BunyanException(BunyanError.NotFound, "الطرف غير موجود.");

    private static void Validate(SavePartyRequest request)
    {
        var problems = PartyRules.Check(request.Code, request.Name);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string KindName(PartyKind kind) => kind == PartyKind.Customer ? "عميل" : "مقاول";

    private static PartyView View(Party p) =>
        new(p.Id, p.Kind, p.Code, p.Name, p.Phone, p.TaxNumber, p.Address, p.IsActive);
}
