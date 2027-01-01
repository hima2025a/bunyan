using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// التقارير من دفتر اليومية نفسه: ميزان المراجعة وأرصدة النقدية والبنوك وحركة المشروع من القيود،
/// وأعمار الديون من المستندات غير المسددة بحسب تاريخها (بلا تخصيص دفعات لمستند بعينه).
/// </summary>
public sealed class FinancialReportService(BunyanDbContext db, IAuthorizer authorizer, IUserContext session)
    : IFinancialReportService
{
    private const string VatInputCode = "1250";
    private const string VatOutputCode = "2150";

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<VatReport> VatAsync(DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var codes = new[] { VatInputCode, VatOutputCode };

        var query = from line in db.JournalLines.AsNoTracking()
                    join entry in db.JournalEntries.AsNoTracking() on line.EntryId equals entry.Id
                    join account in db.Accounts.AsNoTracking() on line.AccountId equals account.Id
                    where line.CompanyId == CompanyId && codes.Contains(account.Code)
                    select new { account.Code, account.Name, line.Debit, line.Credit, entry.EntryDate };

        if (from is { } start)
            query = query.Where(x => x.EntryDate >= start);
        if (to is { } end)
            query = query.Where(x => x.EntryDate <= end);

        var rows = await query.ToListAsync(ct);

        var lines = rows
            .GroupBy(x => new { x.Code, x.Name })
            .OrderBy(g => g.Key.Code)
            .Select(g => new VatReportLine(g.Key.Code, g.Key.Name, g.Sum(x => x.Debit), g.Sum(x => x.Credit),
                g.Sum(x => x.Credit) - g.Sum(x => x.Debit)))
            .ToList();

        var output = lines.Where(l => l.AccountCode == VatOutputCode).Sum(l => l.Net);
        var input = -lines.Where(l => l.AccountCode == VatInputCode).Sum(l => l.Net);

        return new VatReport(from, to, output, input, output - input, lines);
    }

    public async Task<IReadOnlyList<TrialBalanceRow>> TrialBalanceAsync(DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = from line in db.JournalLines.AsNoTracking()
                    join entry in db.JournalEntries.AsNoTracking() on line.EntryId equals entry.Id
                    where line.CompanyId == CompanyId
                    select new { line.AccountId, entry.EntryDate, line.Debit, line.Credit };

        if (from is { } start)
            query = query.Where(x => x.EntryDate >= start);
        if (to is { } end)
            query = query.Where(x => x.EntryDate <= end);

        var rows = await query.ToListAsync(ct);
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.CompanyId == CompanyId)
            .ToDictionaryAsync(a => a.Id, ct);

        return rows.GroupBy(r => r.AccountId)
            .Select(g => new TrialBalanceRow(
                g.Key,
                accounts.TryGetValue(g.Key, out var account) ? account.Code : "",
                accounts.TryGetValue(g.Key, out var named) ? named.Name : "",
                g.Sum(x => x.Debit), g.Sum(x => x.Credit), g.Sum(x => x.Debit) - g.Sum(x => x.Credit)))
            .OrderBy(r => r.Code)
            .ToList();
    }

    public async Task<IReadOnlyList<LedgerRow>> LedgerAsync(Guid accountId, DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = from line in db.JournalLines.AsNoTracking()
                    join entry in db.JournalEntries.AsNoTracking() on line.EntryId equals entry.Id
                    join document in db.Documents.AsNoTracking() on entry.DocumentId equals document.Id
                    where line.CompanyId == CompanyId && line.AccountId == accountId
                    select new { entry.EntryDate, document.DocType, document.Number, line.Debit, line.Credit, entry.Id };

        if (from is { } start)
            query = query.Where(x => x.EntryDate >= start);
        if (to is { } end)
            query = query.Where(x => x.EntryDate <= end);

        var rows = await query.OrderBy(x => x.EntryDate).ThenBy(x => x.Number).ToListAsync(ct);

        long running = 0;
        return rows.Select(row =>
        {
            running += row.Debit - row.Credit;
            return new LedgerRow(row.EntryDate, row.DocType, row.Number, $"قيد {row.Id.ToString()[..8]}",
                row.Debit, row.Credit, running);
        }).ToList();
    }

    public async Task<IReadOnlyList<AccountBalanceRow>> CashAndBankAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var codes = new[] { "1110", "1120", "1160" };
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.CompanyId == CompanyId && codes.Contains(a.Code))
            .ToListAsync(ct);

        var balances = await db.JournalLines.AsNoTracking()
            .Where(l => l.CompanyId == CompanyId)
            .GroupBy(l => l.AccountId)
            .Select(g => new { AccountId = g.Key, Balance = g.Sum(x => x.Debit) - g.Sum(x => x.Credit) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Balance, ct);

        return accounts
            .OrderBy(a => a.Code)
            .Select(a => new AccountBalanceRow(a.Id, a.Code, a.Name, balances.GetValueOrDefault(a.Id)))
            .ToList();
    }

    public async Task<IReadOnlyList<ProjectMovementRow>> ProjectMovementAsync(Guid projectId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var rows = await (from line in db.JournalLines.AsNoTracking()
                          join account in db.Accounts.AsNoTracking() on line.AccountId equals account.Id
                          where line.CompanyId == CompanyId && line.ProjectId == projectId
                          select new { account.Code, account.Name, line.Debit, line.Credit })
            .ToListAsync(ct);

        return rows.GroupBy(r => new { r.Code, r.Name })
            .Select(g => new ProjectMovementRow($"{g.Key.Code} — {g.Key.Name}",
                g.Sum(x => x.Debit), g.Sum(x => x.Credit), g.Sum(x => x.Debit) - g.Sum(x => x.Credit)))
            .OrderBy(r => r.Group)
            .ToList();
    }

    public async Task<IReadOnlyList<AgeingRow>> AgeingAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var documents = new List<(string Party, string Kind, DateOnly Date, long Amount)>();

        var purchases = await (from invoice in db.PurchaseInvoices.AsNoTracking()
                               join supplier in db.Suppliers.AsNoTracking() on invoice.SupplierId equals supplier.Id
                               where invoice.CompanyId == CompanyId && invoice.Status == PurchaseStatus.Posted
                               select new { supplier.Name, invoice.InvoiceDate, invoice.Total })
            .ToListAsync(ct);
        documents.AddRange(purchases.Select(p => (p.Name, "مشتريات", p.InvoiceDate, p.Total)));

        var certificates = await db.Certificates.AsNoTracking()
            .Where(c => c.CompanyId == CompanyId && c.Status == CertificateStatus.Posted && c.Kind != CertificateKind.Client)
            .Select(c => new { c.PayeeName, c.PeriodTo, c.NetValue })
            .ToListAsync(ct);
        documents.AddRange(certificates.Select(c => (c.PayeeName, "مستخلص مقاول", c.PeriodTo, c.NetValue)));

        var clientCertificates = await db.Certificates.AsNoTracking()
            .Where(c => c.CompanyId == CompanyId && c.Status == CertificateStatus.Posted && c.Kind == CertificateKind.Client)
            .Select(c => new { c.PeriodTo, c.NetValue })
            .ToListAsync(ct);
        documents.AddRange(clientCertificates.Select(c => ("عملاء المشروعات", "مستخلص عميل", c.PeriodTo, c.NetValue)));

        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.CompanyId == CompanyId)
            .Select(p => new { p.PartyName, p.Amount })
            .ToListAsync(ct);
        var paidByParty = payments.GroupBy(p => p.PartyName)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

        // تخصيص مبسّط: إجمالي المدفوعات للجهة يُخصم من أقدم المستندات أولًا (FIFO) لحساب الأعمار.
        var result = new List<AgeingRow>();
        foreach (var party in documents.GroupBy(d => d.Party))
        {
            var remaining = paidByParty.GetValueOrDefault(party.Key);
            long current = 0, days30 = 0, days60 = 0, days90 = 0, older = 0;

            foreach (var document in party.OrderBy(d => d.Date))
            {
                var amount = document.Amount;
                if (remaining >= amount)
                {
                    remaining -= amount;
                    continue;
                }

                amount -= remaining;
                remaining = 0;

                var age = today.DayNumber - document.Date.DayNumber;
                if (age <= 30) current += amount;
                else if (age <= 60) days30 += amount;
                else if (age <= 90) days60 += amount;
                else if (age <= 120) days90 += amount;
                else older += amount;
            }

            if (current + days30 + days60 + days90 + older > 0)
                result.Add(new AgeingRow(party.Key, party.First().Kind, current, days30, days60, days90, older));
        }

        return result.OrderByDescending(r => r.Older + r.Days90).ToList();
    }
}
