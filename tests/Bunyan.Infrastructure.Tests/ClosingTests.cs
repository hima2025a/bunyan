using Bunyan.Application;
using Bunyan.Domain;

namespace Bunyan.Infrastructure.Tests;

/// <summary>الإقفال: شهر مقفل يمنع الترحيل، وإعادة فتحه تُعيده، وإقفال السنة يفتح السنة التالية.</summary>
public sealed class ClosingTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static ClosingService Service(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)));

    [Fact]
    public async Task Closing_a_month_blocks_posting_and_reopening_restores_it()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var closing = Service(db, session);

        await closing.CloseMonthAsync(2027, 1);

        var posting = new PostingService(db, new Authorizer(session), session,
            new AuditLogService(db, session, new Authorizer(session)));
        var blocked = await Assert.ThrowsAsync<BunyanException>(() => posting.PostAsync(new PostingRequest(
            t.CompanyA, "TEST", new DateOnly(2027, 1, 15), Guid.CreateVersion7(), null,
            [
                new JournalLine { CompanyId = t.CompanyA, AccountId = t.CashA, Debit = 100 },
                new JournalLine { CompanyId = t.CompanyA, AccountId = t.RevenueA, Credit = 100 },
            ]), CancellationToken.None));
        Assert.Equal(BunyanError.PeriodNotOpen, blocked.Error);

        await closing.ReopenMonthAsync(2027, 1);
        var document = await posting.PostAsync(new PostingRequest(
            t.CompanyA, "TEST", new DateOnly(2027, 1, 15), Guid.CreateVersion7(), null,
            [
                new JournalLine { CompanyId = t.CompanyA, AccountId = t.CashA, Debit = 100 },
                new JournalLine { CompanyId = t.CompanyA, AccountId = t.RevenueA, Credit = 100 },
            ]), CancellationToken.None);
        Assert.Equal("TEST", document.DocType);
    }

    [Fact]
    public async Task Closing_a_year_closes_its_months_and_opens_the_next_year()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var closing = Service(db, session);

        var closedYear = await closing.CloseYearAsync(2027);
        Assert.Equal(12, closedYear.Count);
        Assert.All(closedYear, period => Assert.True(period.IsClosed));

        var nextYear = await closing.PeriodsAsync(2028);
        Assert.Equal(12, nextYear.Count);
        Assert.All(nextYear, period => Assert.False(period.IsClosed));
    }

    [Fact]
    public async Task Opening_balances_read_the_ledger_before_the_year()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var posting = new PostingService(db, new Authorizer(session), session,
            new AuditLogService(db, session, new Authorizer(session)));

        // الفترة 12/2026 مقفلة في بيانات الاختبار؛ تُفتح أولًا ثم يُرحَّل قيد افتتاحي.
        await Service(db, session).ReopenMonthAsync(2026, 12);

        await posting.PostAsync(new PostingRequest(
            t.CompanyA, "OPEN", new DateOnly(2026, 12, 15), Guid.CreateVersion7(), null,
            [
                new JournalLine { CompanyId = t.CompanyA, AccountId = t.CashA, Debit = 5_000_00L },
                new JournalLine { CompanyId = t.CompanyA, AccountId = t.RevenueA, Credit = 5_000_00L },
            ]), CancellationToken.None);

        var opening = await Service(db, session).OpeningBalancesAsync(2027);
        Assert.Contains(opening, row => row.AccountId == t.CashA && row.Balance == 5_000_00L);
        Assert.Contains(opening, row => row.AccountId == t.RevenueA && row.Balance == -5_000_00L);
    }

    [Fact]
    public async Task Closing_requires_permission()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var reader = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ViewAccounting);

        var failure = await Assert.ThrowsAsync<BunyanException>(() => Service(db, reader).CloseMonthAsync(2027, 1));
        Assert.Equal(BunyanError.NotAuthorized, failure.Error);
    }
}
