using Bunyan.Application;
using Bunyan.Domain;

namespace Bunyan.Infrastructure.Tests;

/// <summary>التقارير من دفتر اليومية: الميزان متوازن، والدفتر يتراكم، والأرصدة والحركة تُجمَّع صحيحًا.</summary>
public sealed class FinancialReportTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static FinancialReportService Reports(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session);

    private static async Task<Guid> SeedPostedDocumentsAsync(BunyanDbContext db, UserSession session)
    {
        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-REP2", "مشروع التقارير", "عميل", "C-12", new DateOnly(2027, 1, 1), 8_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = new CertificateService(db, new Authorizer(session), session,
            new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

        var client = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 500, 0, null,
            [new CertificateLineInput("أعمال", "م3", 100, 1_000_00L)]));
        await certificates.ApproveAsync(client.Id);
        await certificates.PostAsync(client.Id, Guid.CreateVersion7());

        var expenses = new ExpenseService(db, new Authorizer(session), session,
            new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));
        await expenses.CreateAsync(new CreateExpenseRequest(project.Id, ExpenseCategory.Materials,
            new DateOnly(2027, 1, 20), "مواد", 30_000_00L, PaymentMethod.Cash, null, null), Guid.CreateVersion7());

        return project.Id;
    }

    [Fact]
    public async Task Trial_balance_is_balanced_and_ledger_accumulates()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        await SeedPostedDocumentsAsync(db, session);
        var reports = Reports(db, session);

        var balance = await reports.TrialBalanceAsync();
        Assert.Equal(balance.Sum(r => r.Debit), balance.Sum(r => r.Credit));
        Assert.Contains(balance, r => r.Code == "4100" && r.Credit == 100_000_00L);
        Assert.Contains(balance, r => r.Code == "5120" && r.Debit == 30_000_00L);

        var receivable = balance.Single(r => r.Code == "1210");
        var ledger = await reports.LedgerAsync(receivable.AccountId);
        Assert.NotEmpty(ledger);
        Assert.Equal(receivable.Balance, ledger[^1].RunningBalance);
    }

    [Fact]
    public async Task Cash_bank_and_project_movement_are_reported()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await SeedPostedDocumentsAsync(db, session);
        var reports = Reports(db, session);

        var cash = await reports.CashAndBankAsync();
        var cashAccount = cash.Single(a => a.Code == "1110");
        Assert.Equal(-30_000_00L, cashAccount.Balance);   // مصروف نقدي بلا رصيد افتتاحي

        var movement = await reports.ProjectMovementAsync(projectId);
        Assert.Contains(movement, r => r.Group.StartsWith("4100") && r.Credit == 100_000_00L);
        Assert.Contains(movement, r => r.Group.StartsWith("5120") && r.Debit == 30_000_00L);
    }

    [Fact]
    public async Task Ageing_buckets_unpaid_documents()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        await SeedPostedDocumentsAsync(db, session);
        var reports = Reports(db, session);

        var ageing = await reports.AgeingAsync();
        Assert.Contains(ageing, r => r.Kind == "مستخلص عميل" && r.Current > 0);
    }

    [Fact]
    public async Task Reports_require_accounting_permission()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var denied = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.None);

        var failure = await Assert.ThrowsAsync<BunyanException>(
            () => new FinancialReportService(db, new Authorizer(denied), denied).TrialBalanceAsync());
        Assert.Equal(BunyanError.NotAuthorized, failure.Error);
    }
}
