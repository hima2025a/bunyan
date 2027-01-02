using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// المشتريات: فاتورة مورد على مشروع. الترحيل يمر عبر PostingService نفسه:
/// تكلفة مواد على المشروع (5120) مدين = دائنون للمورد (2110).
/// </summary>
public sealed class PurchaseService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit,
    IPostingService posting) : IPurchaseService
{
    /// <summary>حساب المواد القديم: لم تعد الفاتورة تُقيَّد عليه، تُقيَّد على المخزون.</summary>
    public const string MaterialAccountCode = "5120";

    /// <summary>
    /// فاتورة المشتريات تُدخل المواد إلى المخزون (١١٤٠)، والتكلفة تُعترف عند الصرف على المشروع.
    /// لو قُيّدت على ٥١٢٠ مباشرة لصارت كل مشترى تكلفةً في يوم الشراء، ولظهرت المادة الواحدة
    /// تكلفةً مرتين: عند الشراء وعند الصرف.
    /// </summary>
    public const string InventoryAccountCode = "1140";
    public const string PayableAccountCode = "2110";
    public const string VatInputAccountCode = "1250";

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<SupplierView>> SuppliersAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);
        return await db.Suppliers.AsNoTracking()
            .Where(s => s.CompanyId == CompanyId)
            .OrderBy(s => s.Code)
            .Select(s => new SupplierView(s.Id, s.Code, s.Name, s.Phone, s.TaxNumber, s.IsActive))
            .ToListAsync(ct);
    }

    public Task<SupplierView> CreateSupplierAsync(CreateSupplierRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CreateSupplierCoreAsync(request, ct), ct);

    private async Task<SupplierView> CreateSupplierCoreAsync(CreateSupplierRequest request, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ManageMasterData);

        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name))
            throw new BunyanException(BunyanError.InvalidRequest, "كود المورد واسمه مطلوبان.");

        var code = request.Code.Trim();
        if (await db.Suppliers.AnyAsync(s => s.CompanyId == CompanyId && s.Code == code, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "يوجد مورد بنفس الكود.");

        var supplier = new Supplier
        {
            CompanyId = CompanyId,
            Code = code,
            Name = request.Name.Trim(),
            Phone = request.Phone,
            TaxNumber = request.TaxNumber,
        };

        db.Suppliers.Add(supplier);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.SupplierCreated, "Supplier", supplier.Id,
            $"{supplier.Code} — {supplier.Name}"), ct);

        return new SupplierView(supplier.Id, supplier.Code, supplier.Name, supplier.Phone, supplier.TaxNumber, supplier.IsActive);
    }

    public async Task<IReadOnlyList<PurchaseInvoiceSummary>> ListAsync(Guid? projectId = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = from invoice in db.PurchaseInvoices.AsNoTracking()
                    join project in db.Projects.AsNoTracking() on invoice.ProjectId equals project.Id
                    join supplier in db.Suppliers.AsNoTracking() on invoice.SupplierId equals supplier.Id
                    where invoice.CompanyId == CompanyId
                    orderby invoice.InvoiceDate descending
                    select new { invoice, project, supplier };

        if (projectId is { } id)
            query = query.Where(x => x.invoice.ProjectId == id);

        var rows = await query.ToListAsync(ct);
        var counts = await db.PurchaseLines.AsNoTracking()
            .Where(l => l.CompanyId == CompanyId)
            .GroupBy(l => l.InvoiceId)
            .Select(g => new { InvoiceId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.InvoiceId, x => x.Count, ct);

        return rows.Select(x => new PurchaseInvoiceSummary(
            x.invoice.Id, x.invoice.ProjectId, x.project.Code, x.supplier.Name, x.invoice.InvoiceDate,
            x.invoice.Status, x.invoice.Total, counts.GetValueOrDefault(x.invoice.Id), x.invoice.DocumentId,
            x.invoice.TaxRateBasisPoints, x.invoice.TaxValue)).ToList();
    }

    public async Task<PurchaseInvoiceDetail> GetAsync(Guid invoiceId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);
        var invoice = await db.PurchaseInvoices.AsNoTracking().Include(i => i.Lines)
            .SingleOrDefaultAsync(i => i.CompanyId == CompanyId && i.Id == invoiceId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "الفاتورة غير موجودة.");
        return await ToDetailAsync(invoice, ct);
    }

    public Task<PurchaseInvoiceDetail> CreateAsync(CreatePurchaseRequest request, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CreateCoreAsync(request, ct), ct);

    private async Task<PurchaseInvoiceDetail> CreateCoreAsync(CreatePurchaseRequest request, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.ManageMasterData);

        var supplier = await db.Suppliers.AsNoTracking()
            .SingleOrDefaultAsync(s => s.CompanyId == CompanyId && s.Id == request.SupplierId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المورد غير موجود.");
        if (!supplier.IsActive)
            throw new BunyanException(BunyanError.InvalidRequest, "المورد غير نشط.");

        var project = await db.Projects.AsNoTracking()
            .SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Id == request.ProjectId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المشروع غير موجود.");
        if (project.Status == ProjectStatus.Closed)
            throw new BunyanException(BunyanError.ProjectClosed, "المشروع مغلق، لا تُسجَّل عليه مشتريات.");

        var lines = request.Lines.Select((input, index) => new PurchaseLine
        {
            SortOrder = index + 1,
            Description = (input.Description ?? "").Trim(),
            Unit = (input.Unit ?? "").Trim(),
            Quantity = input.Quantity,
            UnitPrice = input.UnitPrice,
            Amount = PurchaseRules.LineAmount(input.Quantity, input.UnitPrice),
        }).ToList();

        var problems = PurchaseRules.Check(supplier.Name, project.Id, lines);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        var invoice = new PurchaseInvoice
        {
            CompanyId = CompanyId,
            SupplierId = supplier.Id,
            ProjectId = project.Id,
            InvoiceDate = request.InvoiceDate,
            SupplierReference = request.SupplierReference,
            Notes = request.Notes,
            Status = PurchaseStatus.Draft,
            Total = lines.Sum(l => l.Amount),
            TaxRateBasisPoints = request.TaxRateBasisPoints,
            TaxValue = PurchaseRules.TaxAmount(lines.Sum(l => l.Amount), request.TaxRateBasisPoints),
            Lines = lines,
            CreatedByUserId = session.UserId,
        };

        db.PurchaseInvoices.Add(invoice);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.PurchaseCreated, "PurchaseInvoice", invoice.Id,
            $"{supplier.Name} على {project.Code} بإجمالي {invoice.Total}"), ct);

        return await ToDetailAsync(invoice, ct);
    }

    public Task<PurchaseInvoiceDetail> PostAsync(Guid invoiceId, Guid operationId, CancellationToken ct = default) =>
        db.InTransactionAsync(() => PostCoreAsync(invoiceId, operationId, ct), ct);

    private async Task<PurchaseInvoiceDetail> PostCoreAsync(Guid invoiceId, Guid operationId, CancellationToken ct = default)
{
        authorizer.Ensure(Permission.PostDocuments);

        var invoice = await db.PurchaseInvoices.Include(i => i.Lines)
            .SingleOrDefaultAsync(i => i.CompanyId == CompanyId && i.Id == invoiceId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "الفاتورة غير موجودة.");

        if (invoice.Status == PurchaseStatus.Posted)
            throw new BunyanException(BunyanError.DuplicateOperation, "الفاتورة مُرحَّلة بالفعل.");
        // المسودة تُرحَّل مباشرة حين لا تُشترط الموافقة، والمعتمدة تُرحَّل بعد الاعتماد.
        if (invoice.Status is not (PurchaseStatus.Draft or PurchaseStatus.Approved))
            throw new BunyanException(BunyanError.InvalidRequest, "لا تُرحَّل الفاتورة في حالتها الحالية.");
        if (invoice.Total <= 0)
            throw new BunyanException(BunyanError.InvalidRequest, "الفاتورة بلا قيمة.");

        // سياسة الاعتماد: الترحيل ممنوع قبل الاعتماد حين تشترطه الشركة لهذا المبلغ.
        var policy = await db.ApprovalPolicies.AsNoTracking()
            .SingleOrDefaultAsync(p => p.CompanyId == CompanyId, ct);
        if (policy is not null && policy.PurchaseNeedsApproval(invoice.Total + invoice.TaxValue)
            && invoice.Status != PurchaseStatus.Approved)
            throw new BunyanException(BunyanError.InvalidRequest,
                "الفاتورة تحتاج اعتمادًا قبل الترحيل وفق سياسة الشركة. اطلب من صاحب صلاحية الاعتماد أن يعتمدها.");

        var accounts = await EnsureAccountsAsync(ct);
        var lines = new List<JournalLine>
        {
            // مدين المخزون لا التكلفة: المواد تُصبح تكلفة مشروع عند صرفها عليه من المخزن.
            new() { CompanyId = CompanyId, AccountId = accounts.Material, ProjectId = invoice.ProjectId, Debit = invoice.Total },
            new() { CompanyId = CompanyId, AccountId = accounts.Payable, ProjectId = invoice.ProjectId, Credit = invoice.Total + invoice.TaxValue },
        };
        if (invoice.TaxValue > 0)
            lines.Add(new JournalLine { CompanyId = CompanyId, AccountId = accounts.VatInput, ProjectId = invoice.ProjectId, Debit = invoice.TaxValue });

        var document = await posting.PostAsync(new PostingRequest(
            CompanyId, "PURCH", invoice.InvoiceDate, PostingKeys.Once("purchase-post", invoice.Id), invoice.ProjectId, lines), ct);

        invoice.Status = PurchaseStatus.Posted;
        invoice.DocumentId = document.Id;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.PurchasePosted, "PurchaseInvoice", invoice.Id,
            $"ترحيل فاتورة مشتريات بإجمالي {invoice.Total} مستند {document.Number}"), ct);

        return await ToDetailAsync(invoice, ct);
    }

    private async Task<PurchaseInvoiceDetail> ToDetailAsync(PurchaseInvoice invoice, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == invoice.ProjectId, ct);
        var supplier = await db.Suppliers.AsNoTracking().SingleAsync(s => s.Id == invoice.SupplierId, ct);

        return new PurchaseInvoiceDetail(
            invoice.Id, invoice.ProjectId, project.Code, project.Name, supplier.Id, supplier.Name,
            invoice.InvoiceDate, invoice.SupplierReference, invoice.Status, invoice.Total, invoice.Notes,
            invoice.DocumentId,
            invoice.Lines.OrderBy(l => l.SortOrder).Select(l => new PurchaseLineView(
                l.Id, l.Description, l.Unit, l.Quantity, l.UnitPrice, l.Amount)).ToList(),
            invoice.TaxRateBasisPoints, invoice.TaxValue);
    }

    private async Task<(Guid Material, Guid Payable, Guid VatInput)> EnsureAccountsAsync(CancellationToken ct)
    {
        var codes = new[] { InventoryAccountCode, PayableAccountCode, VatInputAccountCode };
        var existing = await db.Accounts
            .Where(a => a.CompanyId == CompanyId && codes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, a => a.Id, ct);

        foreach (var (code, name) in new[]
                 {
                     (InventoryAccountCode, "مخزون مواد"), (PayableAccountCode, "دائنون"),
                     (VatInputAccountCode, "ضريبة مشتريات"),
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

        return (existing[InventoryAccountCode], existing[PayableAccountCode], existing[VatInputAccountCode]);
    }
}
