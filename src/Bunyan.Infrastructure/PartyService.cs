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

    public async Task<PartyStatementView> StatementAsync(Guid partyId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var party = await FindAsync(partyId, ct);
        return await BuildStatementAsync(new PartySubject(party.Id, party.Kind, party.Code, party.Name), ct);
    }

    /// <summary>
    /// كشف بالاسم لجهة قد لا يكون لها سجل في الدليل (مدفوعات مسجّلة باسم نصّي).
    /// يستخدم نفس حساب الكشف بالمعرّف، فلا يختلف رقم الشاشة عن رقم ورقة الطباعة.
    /// </summary>
    public async Task<PartyStatementView> StatementForNameAsync(string partyName, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var name = (partyName ?? "").Trim();
        if (name.Length == 0)
            throw new BunyanException(BunyanError.InvalidRequest, "اسم الجهة مطلوب.");

        var party = await db.Parties.AsNoTracking()
            .FirstOrDefaultAsync(p => p.CompanyId == CompanyId && p.Name == name, ct);

        if (party is not null)
            return await BuildStatementAsync(new PartySubject(party.Id, party.Kind, party.Code, party.Name), ct);

        // بلا سجل: النوع يُستنتج من المستندات — مستخلص عميل باسمها يعني أنها عميل، وإلا فهي مقاول.
        var isCustomer = await (from c in db.Certificates.AsNoTracking()
                                join p in db.Projects.AsNoTracking() on c.ProjectId equals p.Id
                                where c.CompanyId == CompanyId
                                      && c.Status == CertificateStatus.Posted
                                      && c.Kind == CertificateKind.Client
                                      && p.ClientName == name
                                select c.Id).AnyAsync(ct);

        return await BuildStatementAsync(
            new PartySubject(null, isCustomer ? PartyKind.Customer : PartyKind.Subcontractor, "", name), ct);
    }

    /// <summary>جهة الكشف: طرف من الدليل بمعرّفه، أو اسم نصّي بلا سجل.</summary>
    private sealed record PartySubject(Guid? Id, PartyKind Kind, string Code, string Name);

    private async Task<PartyStatementView> BuildStatementAsync(PartySubject subject, CancellationToken ct)
    {
        var rows = new List<(DateOnly Date, string Document, string Reference, long Debit, long Credit)>();
        string note;

        // الأرصدة الافتتاحية سطور في الكشف: بلا سطر لها يكون الرصيد الجاري ناقصًا.
        var openings = subject.Id is { } partyId
            ? await db.PartyOpenings.AsNoTracking()
                .Where(o => o.CompanyId == CompanyId && o.PartyId == partyId)
                .Select(o => new { o.OpeningDate, o.Amount })
                .ToListAsync(ct)
            : [];

        if (subject.Kind == PartyKind.Customer)
        {
            // الربط أولًا؛ ومستخلصات المشروعات القديمة التي بلا ربط تُطابق بالاسم النصي.
            var certificates = await (from c in db.Certificates.AsNoTracking()
                                      join p in db.Projects.AsNoTracking() on c.ProjectId equals p.Id
                                      where c.CompanyId == CompanyId
                                            && c.Status == CertificateStatus.Posted
                                            && c.Kind == CertificateKind.Client
                                            && (p.CustomerId == subject.Id
                                                || (p.CustomerId == null && p.ClientName == subject.Name))
                                      select new { c.PeriodTo, c.Year, c.Number, Total = c.NetValue + c.TaxValue, p.Code })
                .ToListAsync(ct);

            rows.AddRange(openings.Select(o => (o.OpeningDate, "رصيد افتتاحي", "", o.Amount, 0L)));
            rows.AddRange(certificates.Select(c => (c.PeriodTo, $"مستخلص عميل {c.Year}/{c.Number}",
                c.Code, c.Total, 0L)));
            note = "الكشف يشمل مستخلصات العملاء المرحّلة للمشروعات المرتبطة بهذا العميل، أو التي تحمل اسمه النصي.";
        }
        else
        {
            var certificates = await db.Certificates.AsNoTracking()
                .Where(c => c.CompanyId == CompanyId
                            && c.Status == CertificateStatus.Posted
                            && c.Kind != CertificateKind.Client
                            && (c.PayeePartyId == subject.Id
                                || (c.PayeePartyId == null && c.PayeeName == subject.Name)))
                .Select(c => new { c.PeriodTo, c.Year, c.Number, Total = c.NetValue + c.TaxValue })
                .ToListAsync(ct);

            rows.AddRange(openings.Select(o => (o.OpeningDate, "رصيد افتتاحي", "", 0L, o.Amount)));
            rows.AddRange(certificates.Select(c => (c.PeriodTo, $"مستخلص مقاول {c.Year}/{c.Number}",
                "مستخلص", 0L, c.Total)));

            var payments = await db.Payments.AsNoTracking()
                .Where(p => p.CompanyId == CompanyId && p.PartyName == subject.Name)
                .Select(p => new { p.PaymentDate, p.Amount, p.Reference })
                .ToListAsync(ct);

            rows.AddRange(payments.Select(p => (p.PaymentDate, "سند دفع", p.Reference ?? "", p.Amount, 0L)));
            note = "الكشف يشمل مستخلصات المقاول المرحّلة المرتبطة به أو التي تحمل اسمه النصي، والمدفوعات المسجّلة باسمه.";
        }

        long balance = 0;
        var lines = rows
            .OrderBy(r => r.Date).ThenBy(r => r.Document, StringComparer.Ordinal)
            .Select(r =>
            {
                balance += r.Debit - r.Credit;
                return new PartyStatementLine(r.Date, r.Document, r.Reference, r.Debit, r.Credit, balance);
            })
            .ToList();

        // تكوين الموقف: كل حساب على حدة، لأن المحتجز والدفعات المقدمة في حسابات أخرى لا في حساب الطرف.
        var accounts = await AccountBalancesAsync(subject, ct);
        var net = accounts.Sum(a => a.Balance);

        return new PartyStatementView(subject.Id ?? Guid.Empty, subject.Kind, subject.Code, subject.Name,
            balance, lines, note, accounts, net);
    }

    /// <summary>
    /// أرصدة حسابات الطرف من مستنداته المرحّلة، بلا خلط بين الحسابات:
    /// العميل: مدينون ١٢١٠، محتجز ١٢٣٠، دفعات مقدمة ٢١٣٠.
    /// المقاول: دائنون ٢١١٠، محتجز ٢١٤٠، دفعات مقدمة ١٢٤٠.
    /// الحركات المالية تُنسب بالاسم النصي لأنها لا تحمل معرّف طرف.
    /// </summary>
    private async Task<List<PartyAccountBalance>> AccountBalancesAsync(PartySubject subject, CancellationToken ct)
    {
        var movements = await db.FinanceMovements.AsNoTracking()
            .Where(m => m.CompanyId == CompanyId && m.PartyName == subject.Name)
            .Select(m => new { m.Type, m.Amount })
            .ToListAsync(ct);

        long Movements(MovementType type) => movements.Where(m => m.Type == type).Sum(m => m.Amount);

        // الأرصدة الافتتاحية: مبلغ محفوظ مربوط بالطرف ومستنده، لا مستخرج من نص.
        var opening = subject.Id is { } partyId
            ? await db.PartyOpenings.AsNoTracking()
                .Where(o => o.CompanyId == CompanyId && o.PartyId == partyId)
                .SumAsync(o => o.Amount, ct)
            : 0L;

        var rows = new List<(string Code, long Debit, long Credit)>();

        if (subject.Kind == PartyKind.Customer)
        {
            var certificates = await (from c in db.Certificates.AsNoTracking()
                                      join p in db.Projects.AsNoTracking() on c.ProjectId equals p.Id
                                      where c.CompanyId == CompanyId
                                            && c.Status == CertificateStatus.Posted
                                            && c.Kind == CertificateKind.Client
                                            && (p.CustomerId == subject.Id
                                                || (p.CustomerId == null && p.ClientName == subject.Name))
                                      select new { c.NetValue, c.TaxValue, c.RetentionValue, c.AdvanceValue })
                .ToListAsync(ct);

            rows.Add(("1210", opening + certificates.Sum(c => c.NetValue + c.TaxValue), 0));
            rows.Add(("1230", certificates.Sum(c => c.RetentionValue), Movements(MovementType.ClientRetentionReceived)));
            rows.Add(("2130", certificates.Sum(c => c.AdvanceValue), Movements(MovementType.ClientAdvanceReceived)));
        }
        else
        {
            var certificates = await db.Certificates.AsNoTracking()
                .Where(c => c.CompanyId == CompanyId
                            && c.Status == CertificateStatus.Posted
                            && c.Kind != CertificateKind.Client
                            && (c.PayeePartyId == subject.Id
                                || (c.PayeePartyId == null && c.PayeeName == subject.Name)))
                .Select(c => new { c.NetValue, c.TaxValue, c.RetentionValue, c.AdvanceValue })
                .ToListAsync(ct);

            var paid = await db.Payments.AsNoTracking()
                .Where(p => p.CompanyId == CompanyId && p.PartyName == subject.Name)
                .SumAsync(p => p.Amount, ct);

            var bought = await (from invoice in db.PurchaseInvoices.AsNoTracking()
                                join supplier in db.Suppliers.AsNoTracking() on invoice.SupplierId equals supplier.Id
                                where invoice.CompanyId == CompanyId
                                      && invoice.Status == PurchaseStatus.Posted
                                      && supplier.Name == subject.Name
                                select invoice.Total + invoice.TaxValue).SumAsync(ct);

            rows.Add(("2110", paid, opening + bought + certificates.Sum(c => c.NetValue + c.TaxValue)));
            rows.Add(("2140", Movements(MovementType.PayeeRetentionReleased), certificates.Sum(c => c.RetentionValue)));
            rows.Add(("1240", Movements(MovementType.PayeeAdvancePaid), certificates.Sum(c => c.AdvanceValue)));
        }

        var codes = rows.Select(r => r.Code).ToArray();
        var names = await db.Accounts.AsNoTracking()
            .Where(a => a.CompanyId == CompanyId && codes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, a => a.Name, ct);

        // الحساب الذي بلا حركة لا يُعرض: الكشف يعرض ما حدث فعلًا.
        return rows
            .Where(r => r.Debit != 0 || r.Credit != 0)
            .Select(r => new PartyAccountBalance(
                r.Code, names.GetValueOrDefault(r.Code, r.Code), r.Debit, r.Credit, r.Debit - r.Credit))
            .ToList();
    }
}
