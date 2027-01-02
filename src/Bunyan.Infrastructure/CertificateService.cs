using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// مستخلص العميل: يُحرَّر ويُعتمد ثم يُرحَّل عبر PostingService نفسه، فلا مسار محاسبي ثانٍ.
/// القيد: مدينون بالصافي + محتجز لدى العملاء بالمحتجز + دفعات مقدمة بالاسترداد = إيرادات بالإجمالي.
/// </summary>
public sealed class CertificateService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit,
    IPostingService posting) : ICertificateService
{
    public const string ReceivableAccountCode = "1210";
    public const string RetentionAccountCode = "1230";
    public const string AdvanceAccountCode = "2130";
    public const string RevenueAccountCode = "4100";
    // مستخلصات المقاولين الفرعيين والعمالة: تكلفة على المشروع، ومستحق للمقاول، ومحتجز نحتفظ به، ودفعة مقدمة نستردها.
    public const string CostAccountCode = "5110";
    public const string PayableAccountCode = "2110";
    public const string PayableRetentionAccountCode = "2140";
    public const string PayableAdvanceAccountCode = "1240";
    public const string VatInputAccountCode = "1250";
    public const string VatOutputAccountCode = "2150";

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<CertificateSummary>> ListAsync(Guid? projectId = null, CertificateKind? kind = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = from certificate in db.Certificates.AsNoTracking()
                    join project in db.Projects.AsNoTracking() on certificate.ProjectId equals project.Id
                    where certificate.CompanyId == CompanyId
                    orderby certificate.Year descending, certificate.Number descending
                    select new { certificate, project };

        if (projectId is { } id)
            query = query.Where(x => x.certificate.ProjectId == id);
        if (kind is { } certificateKind)
            query = query.Where(x => x.certificate.Kind == certificateKind);

        var rows = await query.ToListAsync(ct);
        var counts = await db.CertificateLines.AsNoTracking()
            .Where(l => l.CompanyId == CompanyId)
            .GroupBy(l => l.CertificateId)
            .Select(g => new { CertificateId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CertificateId, x => x.Count, ct);

        return rows.Select(x => new CertificateSummary(
            x.certificate.Id, x.certificate.Kind, x.certificate.PayeeName, x.certificate.ProjectId, x.project.Code, x.project.Name,
            x.certificate.Year, x.certificate.Number, x.certificate.PeriodFrom, x.certificate.PeriodTo,
            x.certificate.Status, x.certificate.GrossValue, x.certificate.RetentionValue,
            x.certificate.AdvanceValue, x.certificate.NetValue,
            counts.GetValueOrDefault(x.certificate.Id), x.certificate.DocumentId)).ToList();
    }

    public async Task<CertificateDetail> GetAsync(Guid certificateId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);
        var certificate = await LoadAsync(certificateId, tracking: false, ct);
        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == certificate.ProjectId, ct);
        return ToDetail(certificate, project);
    }

    public Task<CertificateDetail> CreateAsync(CreateCertificateRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CreateCoreAsync(request, ct), ct);

    private async Task<CertificateDetail> CreateCoreAsync(CreateCertificateRequest request, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ManageMasterData);

        var project = await db.Projects.AsNoTracking()
            .SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Id == request.ProjectId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المشروع غير موجود.");

        if (project.Status == ProjectStatus.Closed)
            throw new BunyanException(BunyanError.ProjectClosed, "المشروع مغلق، لا يُصدر له مستخلص.");

        var lines = BuildLines(request.Lines);
        await EnsureSubcontractorAsync(request.PayeePartyId, ct);

        var payeeName = (request.PayeeName ?? "").Trim();
        var problems = CertificateRules.Check(request.PeriodFrom, request.PeriodTo,
            request.RetentionBasisPoints, request.AdvanceBasisPoints, lines, request.Kind, payeeName,
            request.TaxRateBasisPoints);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        if (await db.Certificates.AnyAsync(c => c.CompanyId == CompanyId && c.ProjectId == project.Id
                && c.Kind == request.Kind && c.PayeeName == payeeName
                && c.Status != CertificateStatus.Cancelled
                && c.PeriodFrom <= request.PeriodTo && request.PeriodFrom <= c.PeriodTo, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "توجد فترة مستخلص متداخلة لنفس المشروع.");

        var year = request.PeriodTo.Year;
        var number = await db.Certificates
            .Where(c => c.CompanyId == CompanyId && c.Year == year)
            .MaxAsync(c => (long?)c.Number, ct) ?? 0;

        var certificate = new Certificate
        {
            CompanyId = CompanyId,
            ProjectId = project.Id,
            Kind = request.Kind,
            PayeeName = payeeName,
            PayeePartyId = request.PayeePartyId,
            Year = year,
            Number = number + 1,
            PeriodFrom = request.PeriodFrom,
            PeriodTo = request.PeriodTo,
            RetentionBasisPoints = request.RetentionBasisPoints,
            AdvanceBasisPoints = request.AdvanceBasisPoints,
            TaxRateBasisPoints = request.TaxRateBasisPoints,
            Notes = request.Notes,
            Status = CertificateStatus.Draft,
        };

        certificate.Lines = lines;
        Apply(certificate, lines);
        db.Certificates.Add(certificate);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.CertificateCreated, "Certificate", certificate.Id,
            $"{project.Code} مستخلص {certificate.Year}/{certificate.Number} بإجمالي {certificate.GrossValue}"), ct);

        return ToDetail(certificate, project);
    }

    public Task<CertificateDetail> UpdateAsync(Guid certificateId, UpdateCertificateRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => UpdateCoreAsync(certificateId, request, ct), ct);

    private async Task<CertificateDetail> UpdateCoreAsync(Guid certificateId, UpdateCertificateRequest request, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ManageMasterData);

        var certificate = await LoadAsync(certificateId, tracking: true, ct);
        if (certificate.Status != CertificateStatus.Draft)
            throw new BunyanException(BunyanError.CertificateNotEditable, "المستخلص ليس مسودة، لا يُعدّل.");

        await EnsureSubcontractorAsync(request.PayeePartyId, ct);

        var lines = BuildLines(request.Lines);
        var payeeName = (request.PayeeName ?? "").Trim();
        var problems = CertificateRules.Check(request.PeriodFrom, request.PeriodTo,
            request.RetentionBasisPoints, request.AdvanceBasisPoints, lines, request.Kind, payeeName,
            request.TaxRateBasisPoints);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        certificate.PeriodFrom = request.PeriodFrom;
        certificate.PeriodTo = request.PeriodTo;
        certificate.RetentionBasisPoints = request.RetentionBasisPoints;
        certificate.AdvanceBasisPoints = request.AdvanceBasisPoints;
        certificate.TaxRateBasisPoints = request.TaxRateBasisPoints;
        certificate.Notes = request.Notes;
        certificate.PayeePartyId = request.PayeePartyId;

        db.CertificateLines.RemoveRange(certificate.Lines);
        certificate.Lines = lines;
        Apply(certificate, lines);

        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.CertificateUpdated, "Certificate", certificate.Id,
            $"مستخلص {certificate.Year}/{certificate.Number} بإجمالي {certificate.GrossValue}"), ct);

        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == certificate.ProjectId, ct);
        return ToDetail(certificate, project);
    }

    public Task<CertificateDetail> ApproveAsync(Guid certificateId, CancellationToken ct = default) =>
        db.InTransactionAsync(() => ApproveCoreAsync(certificateId, ct), ct);

    private async Task<CertificateDetail> ApproveCoreAsync(Guid certificateId, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ManageMasterData);

        var certificate = await LoadAsync(certificateId, tracking: true, ct);
        if (!CertificateRules.CanMove(certificate.Status, CertificateStatus.Approved))
            throw new BunyanException(BunyanError.CertificateNotEditable, "لا يمكن اعتماد المستخلص في حالته الحالية.");
        if (certificate.Lines.Count == 0)
            throw new BunyanException(BunyanError.InvalidRequest, "المستخلص بلا بنود، لا يُعتمد.");

        certificate.Status = CertificateStatus.Approved;
        certificate.ApprovedAtUtc = DateTime.UtcNow;
        certificate.ApprovedByUserId = session.UserId;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.CertificateApproved, "Certificate", certificate.Id,
            $"اعتماد مستخلص {certificate.Year}/{certificate.Number} بصافي {certificate.NetValue}"), ct);

        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == certificate.ProjectId, ct);
        return ToDetail(certificate, project);
    }

    public Task<CertificateDetail> PostAsync(Guid certificateId, Guid operationId, CancellationToken ct = default) =>
        db.InTransactionAsync(() => PostCoreAsync(certificateId, operationId, ct), ct);

    private async Task<CertificateDetail> PostCoreAsync(Guid certificateId, Guid operationId, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.PostDocuments);

        var certificate = await LoadAsync(certificateId, tracking: true, ct);
        if (certificate.Status == CertificateStatus.Posted)
            throw new BunyanException(BunyanError.CertificateAlreadyPosted, "المستخلص مُرحَّل بالفعل.");
        if (!CertificateRules.CanMove(certificate.Status, CertificateStatus.Posted))
            throw new BunyanException(BunyanError.CertificateNotApproved, "لا يُرحَّل المستخلص قبل اعتماده.");

        var accounts = await EnsureAccountsAsync(ct);
        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == certificate.ProjectId, ct);
        var lines = BuildPostingLines(certificate, accounts);

        var document = await posting.PostAsync(new PostingRequest(
            CompanyId, certificate.Kind == CertificateKind.Client ? "CERT" : "SUBCERT",
            certificate.PeriodTo, PostingKeys.Once("certificate-post", certificate.Id), certificate.ProjectId, lines), ct);

        certificate.Status = CertificateStatus.Posted;
        certificate.DocumentId = document.Id;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.CertificatePosted, "Certificate", certificate.Id,
            $"ترحيل مستخلص {certificate.Year}/{certificate.Number} بصافي {certificate.NetValue} مستند {document.Number}"), ct);

        return ToDetail(certificate, project);
    }

    private async Task<Certificate> LoadAsync(Guid certificateId, bool tracking, CancellationToken ct)
    {
        var query = tracking ? db.Certificates : db.Certificates.AsNoTracking();
        return await query
            .Include(c => c.Lines)
            .SingleOrDefaultAsync(c => c.CompanyId == CompanyId && c.Id == certificateId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المستخلص غير موجود.");
    }

    private static List<CertificateLine> BuildLines(IReadOnlyList<CertificateLineInput> inputs) =>
        inputs.Select((input, index) => new CertificateLine
        {
            SortOrder = index + 1,
            Description = (input.Description ?? "").Trim(),
            Unit = (input.Unit ?? "").Trim(),
            Quantity = input.Quantity,
            UnitPrice = input.UnitPrice,
            Amount = CertificateRules.LineAmount(input.Quantity, input.UnitPrice),
        }).ToList();

    private static void Apply(Certificate certificate, List<CertificateLine> lines)
    {
        var gross = lines.Sum(l => l.Amount);
        var (g, retention, advance, net) = CertificateRules.Totals(
            gross, certificate.RetentionBasisPoints, certificate.AdvanceBasisPoints);

        certificate.GrossValue = g;
        certificate.RetentionValue = retention;
        certificate.AdvanceValue = advance;
        certificate.NetValue = net;
        certificate.TaxValue = CertificateRules.TaxAmount(g, certificate.TaxRateBasisPoints);
    }

    /// <summary>
    /// مستخلص العميل: مدينون بالصافي + محتجز لدى العميل + استرداد دفعة مقدمة = إيرادات بالإجمالي.
    /// مستخلص المقاول/العمالة: تكلفة على المشروع بالإجمالي = مستحق للمقاول بالصافي + محتجز نحتفظ به + استرداد دفعة مقدمة دفعناها.
    /// </summary>
    private List<JournalLine> BuildPostingLines(Certificate certificate, AccountSet accounts)
    {
        var lines = new List<JournalLine>();

        if (certificate.Kind == CertificateKind.Client)
        {
            // الضريبة تُضاف على المستحق من العميل، وتُقيَّد على حساب ضريبة المبيعات المستحقة.
            lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.Receivable, ProjectId = certificate.ProjectId, Debit = certificate.NetValue + certificate.TaxValue });
            if (certificate.RetentionValue > 0)
                lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.Retention, ProjectId = certificate.ProjectId, Debit = certificate.RetentionValue });
            if (certificate.AdvanceValue > 0)
                lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.Advance, ProjectId = certificate.ProjectId, Debit = certificate.AdvanceValue });
            lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.Revenue, ProjectId = certificate.ProjectId, Credit = certificate.GrossValue });
            if (certificate.TaxValue > 0)
                lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.VatOutput, ProjectId = certificate.ProjectId, Credit = certificate.TaxValue });
            return lines;
        }

        lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.Cost, ProjectId = certificate.ProjectId, Debit = certificate.GrossValue });
        if (certificate.TaxValue > 0)
            lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.VatInput, ProjectId = certificate.ProjectId, Debit = certificate.TaxValue });
        lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.Payable, ProjectId = certificate.ProjectId, Credit = certificate.NetValue + certificate.TaxValue });
        if (certificate.RetentionValue > 0)
            lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.PayableRetention, ProjectId = certificate.ProjectId, Credit = certificate.RetentionValue });
        if (certificate.AdvanceValue > 0)
            lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.PayableAdvance, ProjectId = certificate.ProjectId, Credit = certificate.AdvanceValue });
        return lines;
    }

    private sealed record AccountSet(
        Guid Receivable, Guid Retention, Guid Advance, Guid Revenue,
        Guid Cost, Guid Payable, Guid PayableRetention, Guid PayableAdvance,
        Guid VatInput, Guid VatOutput);

    private async Task<AccountSet> EnsureAccountsAsync(CancellationToken ct)
    {
        var codes = new[]
        {
            ReceivableAccountCode, RetentionAccountCode, AdvanceAccountCode, RevenueAccountCode,
            CostAccountCode, PayableAccountCode, PayableRetentionAccountCode, PayableAdvanceAccountCode,
            VatInputAccountCode, VatOutputAccountCode,
        };
        var existing = await db.Accounts
            .Where(a => a.CompanyId == CompanyId && codes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, a => a.Id, ct);

        var missing = new List<Account>();
        foreach (var (code, name) in new[]
                 {
                     (ReceivableAccountCode, "مدينون"),
                     (RetentionAccountCode, "محتجز لدى العملاء"),
                     (AdvanceAccountCode, "دفعات مقدمة من العملاء"),
                     (RevenueAccountCode, "إيرادات"),
                     (CostAccountCode, "تكلفة المشروعات"),
                     (PayableAccountCode, "دائنون"),
                     (PayableRetentionAccountCode, "محتجز مستحق للمقاولين"),
                     (PayableAdvanceAccountCode, "دفعات مقدمة للمقاولين"),
                     (VatInputAccountCode, "ضريبة مشتريات"),
                     (VatOutputAccountCode, "ضريبة مبيعات مستحقة"),
                 })
        {
            if (!existing.ContainsKey(code))
                missing.Add(new Account { CompanyId = CompanyId, Code = code, Name = name });
        }

        if (missing.Count > 0)
        {
            db.Accounts.AddRange(missing);
            await db.SaveChangesAsync(ct);
            foreach (var account in missing)
                existing[account.Code] = account.Id;
        }

        return new AccountSet(
            existing[ReceivableAccountCode], existing[RetentionAccountCode],
            existing[AdvanceAccountCode], existing[RevenueAccountCode],
            existing[CostAccountCode], existing[PayableAccountCode],
            existing[PayableRetentionAccountCode], existing[PayableAdvanceAccountCode],
            existing[VatInputAccountCode], existing[VatOutputAccountCode]);
    }

    private static CertificateDetail ToDetail(Certificate certificate, Project project) => new(
        certificate.Id, certificate.Kind, certificate.PayeeName, certificate.ProjectId, project.Code, project.Name,
        certificate.Year, certificate.Number, certificate.PeriodFrom, certificate.PeriodTo,
        certificate.Status, certificate.RetentionBasisPoints, certificate.AdvanceBasisPoints,
        certificate.GrossValue, certificate.RetentionValue, certificate.AdvanceValue, certificate.NetValue,
        certificate.Notes, certificate.DocumentId,
        certificate.Lines.OrderBy(l => l.SortOrder).Select(l => new CertificateLineView(
            l.Id, l.SortOrder, l.Description, l.Unit, l.Quantity, l.UnitPrice, l.Amount)).ToList(),
        certificate.TaxRateBasisPoints, certificate.TaxValue);

    /// <summary>المقاول المختار يجب أن يكون في نفس الشركة ونوعه «مقاول باطن».</summary>
    private async Task EnsureSubcontractorAsync(Guid? partyId, CancellationToken ct)
    {
        if (partyId is not { } id)
            return;

        var exists = await db.Parties.AnyAsync(p => p.CompanyId == CompanyId && p.Id == id
                                                    && p.Kind == PartyKind.Subcontractor, ct);
        if (!exists)
            throw new BunyanException(BunyanError.InvalidRequest, "المقاول المختار غير موجود في دليل المقاولين.");
    }
}
