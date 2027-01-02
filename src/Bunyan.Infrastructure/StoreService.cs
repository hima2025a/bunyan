using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// المخازن: التوريد يزيد الرصيد ويُحدّث متوسط التكلفة، والصرف يُخرج من الرصيد بتكلفة المتوسط.
/// الترحيل يمر عبر PostingService: توريد = مخزون مدين / دائنون دائن، صرف = تكلفة مواد مدين / مخزون دائن.
/// </summary>
public sealed class StoreService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit,
    IPostingService posting) : IStoreService
{
    public const string InventoryAccountCode = "1140";
    public const string MaterialCostAccountCode = "5120";
    public const string PayableAccountCode = "2110";

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<StoreItemView>> ItemsAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);
        return await db.StoreItems.AsNoTracking()
            .Where(i => i.CompanyId == CompanyId)
            .OrderBy(i => i.Code)
            .Select(i => new StoreItemView(i.Id, i.Code, i.Name, i.Unit, i.QuantityOnHand, i.AverageCost, i.IsActive))
            .ToListAsync(ct);
    }

    public Task<StoreItemView> CreateItemAsync(CreateStoreItemRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CreateItemCoreAsync(request, ct), ct);

    private async Task<StoreItemView> CreateItemCoreAsync(CreateStoreItemRequest request, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ManageMasterData);

        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name))
            throw new BunyanException(BunyanError.InvalidRequest, "كود الصنف واسمه مطلوبان.");

        var code = request.Code.Trim();
        if (await db.StoreItems.AnyAsync(i => i.CompanyId == CompanyId && i.Code == code, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "يوجد صنف بنفس الكود.");

        var item = new StoreItem { CompanyId = CompanyId, Code = code, Name = request.Name.Trim(), Unit = (request.Unit ?? "").Trim() };
        db.StoreItems.Add(item);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.StoreItemCreated, "StoreItem", item.Id,
            $"{item.Code} — {item.Name}"), ct);

        return new StoreItemView(item.Id, item.Code, item.Name, item.Unit, item.QuantityOnHand, item.AverageCost, item.IsActive);
    }

    public async Task<IReadOnlyList<StoreDocumentSummary>> DocumentsAsync(
        StoreDocumentKind? kind = null, Guid? projectId = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = from document in db.StoreDocuments.AsNoTracking()
                    join project in db.Projects.AsNoTracking() on document.ProjectId equals project.Id into projects
                    from project in projects.DefaultIfEmpty()
                    where document.CompanyId == CompanyId
                    orderby document.DocumentDate descending
                    select new { document, project };

        if (kind is { } documentKind)
            query = query.Where(x => x.document.Kind == documentKind);
        if (projectId is { } id)
            query = query.Where(x => x.document.ProjectId == id);

        var rows = await query.ToListAsync(ct);
        var counts = await db.StoreLines.AsNoTracking()
            .Where(l => l.CompanyId == CompanyId)
            .GroupBy(l => l.StoreDocumentId)
            .Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);

        return rows.Select(x => new StoreDocumentSummary(
            x.document.Id, x.document.Kind, x.document.ProjectId, x.project?.Code, x.document.DocumentDate,
            x.document.Status, x.document.Total, counts.GetValueOrDefault(x.document.Id), x.document.DocumentId)).ToList();
    }

    public async Task<StoreDocumentDetail> GetAsync(Guid documentId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);
        var document = await db.StoreDocuments.AsNoTracking().Include(d => d.Lines)
            .SingleOrDefaultAsync(d => d.CompanyId == CompanyId && d.Id == documentId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "الحركة المخزنية غير موجودة.");
        return await ToDetailAsync(document, ct);
    }

    public Task<StoreDocumentDetail> CreateAsync(CreateStoreDocumentRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CreateCoreAsync(request, ct), ct);

    private async Task<StoreDocumentDetail> CreateCoreAsync(CreateStoreDocumentRequest request, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ManageMasterData);

        var items = await db.StoreItems.AsNoTracking()
            .Where(i => i.CompanyId == CompanyId)
            .ToDictionaryAsync(i => i.Id, ct);

        if (request.ProjectId is { } projectId)
        {
            var project = await db.Projects.AsNoTracking()
                .SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Id == projectId, ct)
                ?? throw new BunyanException(BunyanError.NotFound, "المشروع غير موجود.");
            if (project.Status == ProjectStatus.Closed)
                throw new BunyanException(BunyanError.ProjectClosed, "المشروع مغلق، لا تُسجَّل عليه حركة مخزنية.");
        }

        var lines = request.Lines.Select((input, index) =>
        {
            if (!items.TryGetValue(input.ItemId, out var item))
                throw new BunyanException(BunyanError.NotFound, "صنف غير موجود في الحركة.");
            var unitCost = request.Kind == StoreDocumentKind.Receipt ? input.UnitCost : item.AverageCost;
            return new StoreLine
            {
                CompanyId = CompanyId,
                ItemId = item.Id,
                SortOrder = index + 1,
                Quantity = input.Quantity,
                UnitCost = unitCost,
                Amount = StoreRules.LineAmount(input.Quantity, unitCost),
            };
        }).ToList();

        var problems = StoreRules.Check(request.Kind, request.ProjectId, lines);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        var document = new StoreDocument
        {
            CompanyId = CompanyId,
            Kind = request.Kind,
            ProjectId = request.ProjectId,
            SupplierId = request.SupplierId,
            DocumentDate = request.DocumentDate,
            Notes = request.Notes,
            Total = lines.Sum(l => l.Amount),
            Lines = lines,
            CreatedByUserId = session.UserId,
        };

        db.StoreDocuments.Add(document);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.StoreDocumentCreated, "StoreDocument", document.Id,
            $"{request.Kind} بإجمالي {document.Total}"), ct);

        return await ToDetailAsync(document, ct);
    }

    public Task<StoreDocumentDetail> PostAsync(Guid documentId, Guid operationId, CancellationToken ct = default) =>
        db.InTransactionAsync(() => PostCoreAsync(documentId, operationId, ct), ct);

    private async Task<StoreDocumentDetail> PostCoreAsync(Guid documentId, Guid operationId, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.PostDocuments);

        // قفل الحركة أولًا: طلبان متزامنان لترحيل نفس الحركة لا يمرّان معًا.
        await db.LockStoreDocumentAsync(documentId, ct);

        var document = await db.StoreDocuments.Include(d => d.Lines)
            .SingleOrDefaultAsync(d => d.CompanyId == CompanyId && d.Id == documentId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "الحركة المخزنية غير موجودة.");

        if (document.Status == StoreStatus.Posted)
            throw new BunyanException(BunyanError.DuplicateOperation, "الحركة مُرحَّلة بالفعل.");
        if (document.Lines.Count == 0)
            throw new BunyanException(BunyanError.InvalidRequest, "الحركة بلا بنود.");

        // قفل الأصناف قبل قراءة أرصدتها: القراءة بعد القفل تحمل الرصيد الحالي لا صورة قديمة.
        await db.LockStoreItemsAsync(document.Lines.Select(l => l.ItemId), ct);

        var items = await db.StoreItems
            .Where(i => i.CompanyId == CompanyId)
            .ToDictionaryAsync(i => i.Id, ct);

        // فحص الرصيد قبل أي تعديل، لكل صنف.
        if (document.Kind == StoreDocumentKind.Issue)
        {
            foreach (var group in document.Lines.GroupBy(l => l.ItemId))
            {
                var item = items[group.Key];
                var needed = group.Sum(l => l.Quantity);
                if (item.QuantityOnHand < needed)
                    throw new BunyanException(BunyanError.InvalidRequest,
                        $"رصيد الصنف «{item.Name}» لا يكفي: المتاح {item.QuantityOnHand} والمطلوب {needed}.");
            }
        }

        // تقييم الصرف بمتوسط التكلفة الحالي.
        if (document.Kind == StoreDocumentKind.Issue)
        {
            foreach (var line in document.Lines)
            {
                line.UnitCost = items[line.ItemId].AverageCost;
                line.Amount = StoreRules.LineAmount(line.Quantity, line.UnitCost);
            }
            document.Total = document.Lines.Sum(l => l.Amount);
        }

        var accounts = await EnsureAccountsAsync(ct);
        var debit = document.Kind == StoreDocumentKind.Receipt ? accounts.Inventory : accounts.MaterialCost;
        var credit = document.Kind == StoreDocumentKind.Receipt ? accounts.Payable : accounts.Inventory;
        var lines = new List<JournalLine>
        {
            new() { CompanyId = CompanyId, AccountId = debit, ProjectId = document.ProjectId, Debit = document.Total },
            new() { CompanyId = CompanyId, AccountId = credit, ProjectId = document.ProjectId, Credit = document.Total },
        };

        var accountingDocument = await posting.PostAsync(new PostingRequest(
            CompanyId, document.Kind == StoreDocumentKind.Receipt ? "STOREREC" : "STOREISS",
            document.DocumentDate, PostingKeys.Once("store-post", document.Id), document.ProjectId, lines), ct);

        // تحديث الأرصدة بعد نجاح القيد.
        foreach (var group in document.Lines.GroupBy(l => l.ItemId))
        {
            var item = items[group.Key];
            var quantity = group.Sum(l => l.Quantity);
            if (document.Kind == StoreDocumentKind.Receipt)
            {
                var incomingCost = group.First().UnitCost;
                item.AverageCost = StoreRules.WeightedAverage(item.QuantityOnHand, item.AverageCost, quantity, incomingCost);
                item.QuantityOnHand += quantity;
            }
            else
            {
                item.QuantityOnHand -= quantity;
            }
        }

        document.Status = StoreStatus.Posted;
        document.DocumentId = accountingDocument.Id;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.StoreDocumentPosted, "StoreDocument", document.Id,
            $"ترحيل {document.Kind} بإجمالي {document.Total} مستند {accountingDocument.Number}"), ct);

        return await ToDetailAsync(document, ct);
    }

    private async Task<StoreDocumentDetail> ToDetailAsync(StoreDocument document, CancellationToken ct)
    {
        var items = await db.StoreItems.AsNoTracking()
            .Where(i => i.CompanyId == CompanyId)
            .ToDictionaryAsync(i => i.Id, ct);
        var projectCode = document.ProjectId is { } projectId
            ? await db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.Code).SingleOrDefaultAsync(ct)
            : null;

        return new StoreDocumentDetail(
            document.Id, document.Kind, document.ProjectId, projectCode, document.SupplierId,
            document.DocumentDate, document.Status, document.Total, document.Notes, document.DocumentId,
            document.Lines.OrderBy(l => l.SortOrder).Select(l =>
            {
                items.TryGetValue(l.ItemId, out var item);
                return new StoreLineView(l.Id, l.ItemId, item?.Code ?? "", item?.Name ?? "", item?.Unit ?? "",
                    l.Quantity, l.UnitCost, l.Amount);
            }).ToList());
    }

    private async Task<(Guid Inventory, Guid MaterialCost, Guid Payable)> EnsureAccountsAsync(CancellationToken ct)
    {
        var codes = new[] { InventoryAccountCode, MaterialCostAccountCode, PayableAccountCode };
        var existing = await db.Accounts
            .Where(a => a.CompanyId == CompanyId && codes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, a => a.Id, ct);

        foreach (var (code, name) in new[]
                 {
                     (InventoryAccountCode, "مخزون"), (MaterialCostAccountCode, "مواد ومشتريات"), (PayableAccountCode, "دائنون"),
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

        return (existing[InventoryAccountCode], existing[MaterialCostAccountCode], existing[PayableAccountCode]);
    }
}
