using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// المعدات: تشغيل معدة على مشروع يُحمَّل على تكلفة المعدات (5140).
/// المملوكة تُقابَل بحساب تشغيل داخلي (5150) لأن التكلفة توزيع بين مشروعات الشركة،
/// والمستأجرة تُقابَل بدائنون (2110) لأنها تكلفة خارجة فعلًا.
/// </summary>
public sealed class EquipmentService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit,
    IPostingService posting) : IEquipmentService
{
    public const string EquipmentCostAccountCode = "5140";
    public const string InternalRecoveryAccountCode = "5150";
    public const string PayableAccountCode = "2110";

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<EquipmentView>> ListAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);
        return await db.Equipment.AsNoTracking()
            .Where(e => e.CompanyId == CompanyId)
            .OrderBy(e => e.Code)
            .Select(e => new EquipmentView(e.Id, e.Code, e.Name, e.IsRented, e.HourlyRate, e.IsActive))
            .ToListAsync(ct);
    }

    public Task<EquipmentView> CreateAsync(CreateEquipmentRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CreateCoreAsync(request, ct), ct);

    private async Task<EquipmentView> CreateCoreAsync(CreateEquipmentRequest request, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ManageMasterData);

        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name))
            throw new BunyanException(BunyanError.InvalidRequest, "كود المعدة واسمها مطلوبان.");
        if (request.HourlyRate < 0)
            throw new BunyanException(BunyanError.InvalidRequest, "سعر الساعة لا يكون سالبًا.");

        var code = request.Code.Trim();
        if (await db.Equipment.AnyAsync(e => e.CompanyId == CompanyId && e.Code == code, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "توجد معدة بنفس الكود.");

        var equipment = new Equipment
        {
            CompanyId = CompanyId, Code = code, Name = request.Name.Trim(),
            IsRented = request.IsRented, HourlyRate = request.HourlyRate,
        };

        db.Equipment.Add(equipment);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.EquipmentCreated, "Equipment", equipment.Id,
            $"{equipment.Code} — {equipment.Name}"), ct);

        return new EquipmentView(equipment.Id, equipment.Code, equipment.Name, equipment.IsRented, equipment.HourlyRate, equipment.IsActive);
    }

    public async Task<IReadOnlyList<EquipmentUsageView>> UsageAsync(Guid? projectId = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = from usage in db.EquipmentUsage.AsNoTracking()
                    join equipment in db.Equipment.AsNoTracking() on usage.EquipmentId equals equipment.Id
                    join project in db.Projects.AsNoTracking() on usage.ProjectId equals project.Id
                    where usage.CompanyId == CompanyId
                    orderby usage.UsageDate descending
                    select new { usage, equipment, project };

        if (projectId is { } id)
            query = query.Where(x => x.usage.ProjectId == id);

        return (await query.ToListAsync(ct)).Select(x => new EquipmentUsageView(
            x.usage.Id, x.usage.EquipmentId, x.equipment.Name, x.usage.ProjectId, x.project.Code,
            x.usage.UsageDate, x.usage.Hours, x.usage.HourlyRate, x.usage.Amount, x.usage.DocumentId)).ToList();
    }

    public Task<EquipmentUsageView> RecordUsageAsync(CreateEquipmentUsageRequest request, Guid operationId, CancellationToken ct = default) =>
        db.InTransactionAsync(() => RecordUsageCoreAsync(request, operationId, ct), ct);

    private async Task<EquipmentUsageView> RecordUsageCoreAsync(CreateEquipmentUsageRequest request, Guid operationId, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.PostDocuments);

        var equipment = await db.Equipment.AsNoTracking()
            .SingleOrDefaultAsync(e => e.CompanyId == CompanyId && e.Id == request.EquipmentId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المعدة غير موجودة.");
        if (!equipment.IsActive)
            throw new BunyanException(BunyanError.InvalidRequest, "المعدة غير نشطة.");

        var project = await db.Projects.AsNoTracking()
            .SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Id == request.ProjectId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المشروع غير موجود.");
        if (project.Status == ProjectStatus.Closed)
            throw new BunyanException(BunyanError.ProjectClosed, "المشروع مغلق، لا يُسجَّل عليه تشغيل معدات.");

        var problems = EquipmentRules.Check(request.Hours, equipment.HourlyRate, request.ProjectId);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        var amount = EquipmentRules.Amount(request.Hours, equipment.HourlyRate);
        if (amount <= 0)
            throw new BunyanException(BunyanError.InvalidRequest, "قيمة التشغيل صفر، راجع الساعات وسعر الساعة.");

        var accounts = await EnsureAccountsAsync(ct);
        var credit = equipment.IsRented ? accounts.Payable : accounts.InternalRecovery;
        var lines = new List<JournalLine>
        {
            new() { CompanyId = CompanyId, AccountId = accounts.EquipmentCost, ProjectId = project.Id, Debit = amount },
            new() { CompanyId = CompanyId, AccountId = credit, ProjectId = project.Id, Credit = amount },
        };

        var document = await posting.PostAsync(new PostingRequest(
            CompanyId, equipment.IsRented ? "EQRENT" : "EQOWN", request.UsageDate, operationId, project.Id, lines), ct);

        // إعادة إرسال نفس الطلب: استخدام المعدة مسجّل للمستند نفسه، فلا تُحسب الساعات مرتين.
        if (await db.EquipmentUsage.AsNoTracking()
                .SingleOrDefaultAsync(u => u.CompanyId == CompanyId && u.DocumentId == document.Id, ct) is { } existing)
            return new EquipmentUsageView(existing.Id, equipment.Id, equipment.Name, project.Id, project.Code,
                existing.UsageDate, existing.Hours, existing.HourlyRate, existing.Amount, existing.DocumentId);

        var usage = new EquipmentUsage
        {
            CompanyId = CompanyId,
            EquipmentId = equipment.Id,
            ProjectId = project.Id,
            UsageDate = request.UsageDate,
            Hours = request.Hours,
            HourlyRate = equipment.HourlyRate,
            Amount = amount,
            Notes = request.Notes,
            DocumentId = document.Id,
            CreatedByUserId = session.UserId,
        };

        db.EquipmentUsage.Add(usage);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.EquipmentUsageRecorded, "EquipmentUsage", usage.Id,
            $"{equipment.Name} على {project.Code}: {usage.Hours} ساعة بمبلغ {usage.Amount}"), ct);

        return new EquipmentUsageView(usage.Id, equipment.Id, equipment.Name, project.Id, project.Code,
            usage.UsageDate, usage.Hours, usage.HourlyRate, usage.Amount, usage.DocumentId);
    }

    public async Task<IReadOnlyList<EquipmentProjectTotal>> TotalsAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var rows = await (from usage in db.EquipmentUsage.AsNoTracking()
                          join project in db.Projects.AsNoTracking() on usage.ProjectId equals project.Id
                          where usage.CompanyId == CompanyId
                          select new { usage.ProjectId, project.Code, usage.Amount, usage.Hours })
            .ToListAsync(ct);

        return rows.GroupBy(r => new { r.ProjectId, r.Code })
            .Select(g => new EquipmentProjectTotal(g.Key.ProjectId, g.Key.Code, g.Sum(x => x.Amount), g.Sum(x => x.Hours)))
            .OrderBy(t => t.ProjectCode)
            .ToList();
    }

    private async Task<(Guid EquipmentCost, Guid InternalRecovery, Guid Payable)> EnsureAccountsAsync(CancellationToken ct)
    {
        var codes = new[] { EquipmentCostAccountCode, InternalRecoveryAccountCode, PayableAccountCode };
        var existing = await db.Accounts
            .Where(a => a.CompanyId == CompanyId && codes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, a => a.Id, ct);

        foreach (var (code, name) in new[]
                 {
                     (EquipmentCostAccountCode, "معدات وآليات"),
                     (InternalRecoveryAccountCode, "تشغيل معدات داخلي"),
                     (PayableAccountCode, "دائنون"),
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

        return (existing[EquipmentCostAccountCode], existing[InternalRecoveryAccountCode], existing[PayableAccountCode]);
    }
}
