using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// المدفوعات: سداد لمورد أو مقاول من النقدية أو البنك، بقيد دائنون مدين / نقدية أو بنك دائن.
/// الأرصدة تُجمَّع بالاسم من فواتير المشتريات المُرحَّلة ومستخلصات المقاولين المُرحَّلة مقابل المدفوعات.
/// </summary>
public sealed class PaymentService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit,
    IPostingService posting) : IPaymentService
{
    public const string PayableAccountCode = "2110";
    public const string CashAccountCode = "1110";
    public const string BankAccountCode = "1120";

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<PaymentView>> ListAsync(string? partyName = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = from payment in db.Payments.AsNoTracking()
                    join project in db.Projects.AsNoTracking() on payment.ProjectId equals project.Id into projects
                    from project in projects.DefaultIfEmpty()
                    where payment.CompanyId == CompanyId
                    orderby payment.PaymentDate descending
                    select new { payment, project };

        if (!string.IsNullOrWhiteSpace(partyName))
            query = query.Where(x => x.payment.PartyName == partyName);

        return (await query.ToListAsync(ct)).Select(x => new PaymentView(
            x.payment.Id, x.payment.PartyName, x.payment.ProjectId, x.project?.Code, x.payment.PaymentDate,
            x.payment.Amount, x.payment.Method, x.payment.Reference, x.payment.DocumentId)).ToList();
    }

    public async Task<PaymentView> CreateAsync(CreatePaymentRequest request, Guid operationId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.PostDocuments);

        var problems = PaymentRules.Check(request.PartyName, request.Amount, request.PaymentDate);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        if (request.ProjectId is { } projectId)
        {
            var project = await db.Projects.AsNoTracking()
                .SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Id == projectId, ct)
                ?? throw new BunyanException(BunyanError.NotFound, "المشروع غير موجود.");
            if (project.Status == ProjectStatus.Closed)
                throw new BunyanException(BunyanError.ProjectClosed, "المشروع مغلق، لا تُسجَّل عليه مدفوعات.");
        }

        var allocations = await ValidateAllocationsAsync(request, ct);

        var accounts = await EnsureAccountsAsync(ct);
        var credit = request.Method == PaymentMethod.Cash ? accounts.Cash : accounts.Bank;
        var lines = new List<JournalLine>
        {
            new() { CompanyId = CompanyId, AccountId = accounts.Payable, ProjectId = request.ProjectId, Debit = request.Amount },
            new() { CompanyId = CompanyId, AccountId = credit, ProjectId = request.ProjectId, Credit = request.Amount },
        };

        var document = await posting.PostAsync(new PostingRequest(
            CompanyId, request.Method == PaymentMethod.Cash ? "PAYCASH" : "PAYBANK",
            request.PaymentDate, operationId, request.ProjectId, lines), ct);

        var payment = new Payment
        {
            CompanyId = CompanyId,
            PartyName = request.PartyName.Trim(),
            ProjectId = request.ProjectId,
            PaymentDate = request.PaymentDate,
            Amount = request.Amount,
            Method = request.Method,
            Reference = request.Reference,
            Notes = request.Notes,
            DocumentId = document.Id,
            CreatedByUserId = session.UserId,
            Allocations = allocations,
        };

        db.Payments.Add(payment);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.PaymentCreated, "Payment", payment.Id,
            $"{payment.PartyName} بمبلغ {payment.Amount} ({payment.Method})"
            + (allocations.Count == 0 ? "" : $" موزّعة على {allocations.Count} مستند")), ct);

        return new PaymentView(payment.Id, payment.PartyName, payment.ProjectId, null, payment.PaymentDate,
            payment.Amount, payment.Method, payment.Reference, payment.DocumentId);
    }

    /// <summary>
    /// تخصيص الدفعة على مستندات: مجموع التخصيص لا يتجاوز قيمة الدفعة، وكل مستند مرحّل ويخص نفس الجهة،
    /// والمتبقي على المستند لا يصبح سالبًا.
    /// </summary>
    private async Task<List<PaymentAllocation>> ValidateAllocationsAsync(
        CreatePaymentRequest request, CancellationToken ct)
    {
        if (request.Allocations is not { Count: > 0 } wanted)
            return [];

        var partyName = request.PartyName.Trim();
        var total = wanted.Sum(a => a.Amount);
        if (wanted.Any(a => a.Amount <= 0))
            throw new BunyanException(BunyanError.InvalidRequest, "قيمة التخصيص يجب أن تكون أكبر من صفر.");
        if (total > request.Amount)
            throw new BunyanException(BunyanError.InvalidRequest, "مجموع التخصيصات أكبر من قيمة الدفعة.");

        var open = (await OpenDocumentsAsync(partyName, ct)).ToDictionary(d => d.DocumentId);
        var result = new List<PaymentAllocation>();

        foreach (var allocation in wanted)
        {
            if (!open.TryGetValue(allocation.DocumentId, out var document) || document.Kind != allocation.Kind)
                throw new BunyanException(BunyanError.InvalidRequest, "المستند المخصَّص غير مرحّل أو لا يخص هذه الجهة.");
            if (allocation.Amount > document.Remaining)
                throw new BunyanException(BunyanError.InvalidRequest,
                    $"التخصيص أكبر من المتبقي على المستند {document.Reference} ({document.Remaining}).");

            result.Add(new PaymentAllocation
            {
                CompanyId = CompanyId,
                Kind = allocation.Kind,
                DocumentRefId = allocation.DocumentId,
                Amount = allocation.Amount,
            });
        }

        return result;
    }

    public async Task<IReadOnlyList<PaymentAllocationView>> AllocationsAsync(Guid paymentId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var allocations = await db.PaymentAllocations.AsNoTracking()
            .Where(a => a.CompanyId == CompanyId && a.PaymentId == paymentId)
            .ToListAsync(ct);

        var result = new List<PaymentAllocationView>();
        foreach (var allocation in allocations)
            result.Add(await ViewAsync(allocation, ct));
        return result;
    }

    public async Task<PaymentAllocationView> UpdateAllocationAsync(Guid allocationId, long amount, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.PostDocuments);

        var allocation = await db.PaymentAllocations
            .SingleOrDefaultAsync(a => a.CompanyId == CompanyId && a.Id == allocationId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "التخصيص غير موجود.");
        if (amount <= 0)
            throw new BunyanException(BunyanError.InvalidRequest, "قيمة التخصيص يجب أن تكون أكبر من صفر.");

        var document = (await OpenDocumentsForAsync(allocation.Kind, allocation.DocumentRefId, ct))
            ?? throw new BunyanException(BunyanError.NotFound, "المستند المخصَّص غير موجود أو غير مرحّل.");

        // المتبقي الحالي لا يشمل هذا التخصيص، فيُضاف إلى المسموح.
        if (amount > document.Remaining + allocation.Amount)
            throw new BunyanException(BunyanError.InvalidRequest,
                $"المبلغ أكبر من المتبقي على المستند ({document.Remaining + allocation.Amount}).");

        var payment = await db.Payments.AsNoTracking().SingleAsync(p => p.Id == allocation.PaymentId, ct);
        if (amount > payment.Amount)
            throw new BunyanException(BunyanError.InvalidRequest, "قيمة التخصيص أكبر من قيمة الدفعة.");

        allocation.Amount = amount;
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.PaymentAllocationUpdated, "Payment", allocation.PaymentId,
            $"تعديل تخصيص إلى {amount}"), ct);

        return await ViewAsync(allocation, ct);
    }

    public async Task ReleaseAllocationAsync(Guid allocationId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.PostDocuments);

        var allocation = await db.PaymentAllocations
            .SingleOrDefaultAsync(a => a.CompanyId == CompanyId && a.Id == allocationId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "التخصيص غير موجود.");

        var paymentId = allocation.PaymentId;
        var amount = allocation.Amount;
        db.PaymentAllocations.Remove(allocation);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.PaymentAllocationReleased, "Payment", paymentId,
            $"فك تخصيص بمبلغ {amount}"), ct);
    }

    private async Task<PaymentAllocationView> ViewAsync(PaymentAllocation allocation, CancellationToken ct)
    {
        var document = await OpenDocumentsForAsync(allocation.Kind, allocation.DocumentRefId, ct);
        var allocated = await db.PaymentAllocations.AsNoTracking()
            .Where(a => a.CompanyId == CompanyId && a.DocumentRefId == allocation.DocumentRefId)
            .SumAsync(a => a.Amount, ct);

        return new PaymentAllocationView(allocation.Id, allocation.PaymentId, allocation.DocumentRefId,
            allocation.Kind, document?.Reference ?? "مستند", allocation.Amount,
            document?.Total ?? 0, allocated);
    }

    /// <summary>المستند حتى لو كان مغلقًا بالكامل: يُستخدم للتحقق وللعرض.</summary>
    private async Task<OpenDocumentView?> OpenDocumentsForAsync(
        PaymentDocumentKind kind, Guid documentId, CancellationToken ct)
    {
        var allocated = await db.PaymentAllocations.AsNoTracking()
            .Where(a => a.CompanyId == CompanyId && a.DocumentRefId == documentId)
            .SumAsync(a => a.Amount, ct);

        if (kind == PaymentDocumentKind.Certificate)
        {
            var certificate = await db.Certificates.AsNoTracking()
                .Where(c => c.CompanyId == CompanyId && c.Id == documentId && c.Status == CertificateStatus.Posted)
                .Select(c => new { c.Year, c.Number, c.PeriodTo, Total = c.NetValue + c.TaxValue })
                .SingleOrDefaultAsync(ct);
            return certificate is null ? null : new OpenDocumentView(documentId, kind,
                $"مستخلص {certificate.Year}/{certificate.Number}", certificate.PeriodTo,
                certificate.Total, allocated, certificate.Total - allocated);
        }

        var invoice = await db.PurchaseInvoices.AsNoTracking()
            .Where(i => i.CompanyId == CompanyId && i.Id == documentId && i.Status == PurchaseStatus.Posted)
            .Select(i => new { i.InvoiceDate, Total = i.Total + i.TaxValue })
            .SingleOrDefaultAsync(ct);
        return invoice is null ? null : new OpenDocumentView(documentId, kind,
            "فاتورة مشتريات", invoice.InvoiceDate, invoice.Total, allocated, invoice.Total - allocated);
    }

    public async Task<IReadOnlyList<PartyStatementLine>> StatementAsync(string partyName, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var name = (partyName ?? "").Trim();
        if (name.Length == 0)
            return [];

        var rows = new List<(DateOnly Date, string Document, string Reference, long Debit, long Credit)>();

        var purchases = await (from invoice in db.PurchaseInvoices.AsNoTracking()
                               join supplier in db.Suppliers.AsNoTracking() on invoice.SupplierId equals supplier.Id
                               where invoice.CompanyId == CompanyId && invoice.Status == PurchaseStatus.Posted
                                     && supplier.Name == name
                               select new { invoice.InvoiceDate, invoice.SupplierReference, Total = invoice.Total + invoice.TaxValue })
            .ToListAsync(ct);
        rows.AddRange(purchases.Select(i => (i.InvoiceDate, "فاتورة مشتريات", i.SupplierReference ?? "", 0L, i.Total)));

        var certificates = await db.Certificates.AsNoTracking()
            .Where(c => c.CompanyId == CompanyId && c.Status == CertificateStatus.Posted
                        && c.Kind != CertificateKind.Client && c.PayeeName == name)
            .Select(c => new { c.PeriodTo, c.Year, c.Number, Total = c.NetValue + c.TaxValue })
            .ToListAsync(ct);
        rows.AddRange(certificates.Select(c => (c.PeriodTo, $"مستخلص مقاول {c.Year}/{c.Number}", "", 0L, c.Total)));

        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.CompanyId == CompanyId && p.PartyName == name)
            .Select(p => new { p.PaymentDate, p.Reference, p.Amount })
            .ToListAsync(ct);
        rows.AddRange(payments.Select(p => (p.PaymentDate, "سند دفع", p.Reference ?? "", p.Amount, 0L)));

        long balance = 0;
        return rows
            .OrderBy(r => r.Date).ThenBy(r => r.Document, StringComparer.Ordinal)
            .Select(r =>
            {
                balance += r.Debit - r.Credit;
                return new PartyStatementLine(r.Date, r.Document, r.Reference, r.Debit, r.Credit, balance);
            })
            .ToList();
    }

    public async Task<IReadOnlyList<OpenDocumentView>> OpenDocumentsAsync(string partyName, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var name = (partyName ?? "").Trim();
        if (name.Length == 0)
            return [];

        var certificates = await db.Certificates.AsNoTracking()
            .Where(c => c.CompanyId == CompanyId && c.Status == CertificateStatus.Posted
                        && c.Kind != CertificateKind.Client && c.PayeeName == name)
            .Select(c => new
            {
                c.Id, c.Year, c.Number, c.PeriodTo, Total = c.NetValue + c.TaxValue,
            })
            .ToListAsync(ct);

        var purchases = await (from invoice in db.PurchaseInvoices.AsNoTracking()
                               join supplier in db.Suppliers.AsNoTracking() on invoice.SupplierId equals supplier.Id
                               where invoice.CompanyId == CompanyId && invoice.Status == PurchaseStatus.Posted
                                     && supplier.Name == name
                               select new { invoice.Id, invoice.InvoiceDate, Total = invoice.Total + invoice.TaxValue })
            .ToListAsync(ct);

        var allocated = await db.PaymentAllocations.AsNoTracking()
            .Where(a => a.CompanyId == CompanyId)
            .GroupBy(a => a.DocumentRefId)
            .Select(g => new { DocumentId = g.Key, Amount = g.Sum(x => x.Amount) })
            .ToDictionaryAsync(x => x.DocumentId, x => x.Amount, ct);

        var rows = certificates.Select(c => new OpenDocumentView(c.Id, PaymentDocumentKind.Certificate,
                $"مستخلص {c.Year}/{c.Number}", c.PeriodTo, c.Total, allocated.GetValueOrDefault(c.Id),
                c.Total - allocated.GetValueOrDefault(c.Id)))
            .Concat(purchases.Select(i => new OpenDocumentView(i.Id, PaymentDocumentKind.PurchaseInvoice,
                "فاتورة مشتريات", i.InvoiceDate, i.Total, allocated.GetValueOrDefault(i.Id),
                i.Total - allocated.GetValueOrDefault(i.Id))))
            .Where(d => d.Remaining > 0)
            .OrderBy(d => d.Date)
            .ToList();

        return rows;
    }

    public async Task<IReadOnlyList<PayeeBalanceView>> BalancesAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var purchases = await (from invoice in db.PurchaseInvoices.AsNoTracking()
                               join supplier in db.Suppliers.AsNoTracking() on invoice.SupplierId equals supplier.Id
                               where invoice.CompanyId == CompanyId && invoice.Status == PurchaseStatus.Posted
                               select new { supplier.Name, invoice.Total })
            .ToListAsync(ct);

        var certificates = await db.Certificates.AsNoTracking()
            .Where(c => c.CompanyId == CompanyId && c.Status == CertificateStatus.Posted && c.Kind != CertificateKind.Client)
            .Select(c => new { c.PayeeName, c.NetValue, c.RetentionValue })
            .ToListAsync(ct);

        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.CompanyId == CompanyId)
            .Select(p => new { p.PartyName, p.Amount })
            .ToListAsync(ct);

        var names = purchases.Select(p => p.Name)
            .Concat(certificates.Select(c => c.PayeeName))
            .Concat(payments.Select(p => p.PartyName))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct()
            .OrderBy(n => n);

        return names.Select(name =>
        {
            var bought = purchases.Where(p => p.Name == name).Sum(p => p.Total);
            var certified = certificates.Where(c => c.PayeeName == name).Sum(c => c.NetValue);
            var retention = certificates.Where(c => c.PayeeName == name).Sum(c => c.RetentionValue);
            var paid = payments.Where(p => p.PartyName == name).Sum(p => p.Amount);
            return new PayeeBalanceView(name, bought, certified, paid, bought + certified - paid, retention);
        }).ToList();
    }

    private async Task<(Guid Payable, Guid Cash, Guid Bank)> EnsureAccountsAsync(CancellationToken ct)
    {
        var codes = new[] { PayableAccountCode, CashAccountCode, BankAccountCode };
        var existing = await db.Accounts
            .Where(a => a.CompanyId == CompanyId && codes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, a => a.Id, ct);

        foreach (var (code, name) in new[]
                 {
                     (PayableAccountCode, "دائنون"), (CashAccountCode, "نقدية"), (BankAccountCode, "بنك"),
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

        return (existing[PayableAccountCode], existing[CashAccountCode], existing[BankAccountCode]);
    }
}
