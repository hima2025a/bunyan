using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>المصروفات: تُقيَّد على حساب تصنيفها، نقدية أو بنكًا، ومشروعها اختياري.</summary>
public sealed class ExpenseTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static ExpenseService Service(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    [Theory]
    [InlineData(ExpenseCategory.Materials, "5120", PaymentMethod.Cash, "EXPCASH")]
    [InlineData(ExpenseCategory.Admin, "5100", PaymentMethod.Bank, "EXPBANK")]
    [InlineData(ExpenseCategory.Equipment, "5140", PaymentMethod.Bank, "EXPBANK")]
    public async Task Expense_posts_on_category_account(ExpenseCategory category, string accountCode, PaymentMethod method, string docType)
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-EXP", "مشروع المصروفات", "عميل", "C-7", new DateOnly(2027, 1, 1), 1_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var expense = await Service(db, session).CreateAsync(new CreateExpenseRequest(
            project.Id, category, new DateOnly(2027, 1, 18), "مصروف تجريبي", 1_500_00L, method, "R-1", null),
            Guid.CreateVersion7());

        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == expense.DocumentId);
        Assert.Equal(docType, document.DocType);

        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();
        Assert.Equal(1_500_00L, lines.Sum(l => l.Debit));
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));

        var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.CompanyId == t.CompanyA && a.Code == accountCode);
        Assert.Equal(1_500_00L, lines.Single(l => l.AccountId == account.Id).Debit);
        Assert.Contains(await db.AuditEntries.AsNoTracking().ToListAsync(), e => e.Action == AuditAction.ExpenseCreated);
    }

    [Fact]
    public async Task Totals_group_by_category_and_invalid_expenses_are_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var service = Service(db, session);

        await service.CreateAsync(new CreateExpenseRequest(null, ExpenseCategory.Admin, new DateOnly(2027, 1, 5),
            "إيجار مكتب", 300_00L, PaymentMethod.Bank, null, null), Guid.CreateVersion7());
        await service.CreateAsync(new CreateExpenseRequest(null, ExpenseCategory.Admin, new DateOnly(2027, 1, 6),
            "كهرباء", 200_00L, PaymentMethod.Cash, null, null), Guid.CreateVersion7());

        var totals = await service.TotalsAsync();
        var admin = totals.Single(t => t.Category == ExpenseCategory.Admin);
        Assert.Equal(500_00L, admin.Total);
        Assert.Equal(2, admin.Count);

        var zero = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(
            new CreateExpenseRequest(null, ExpenseCategory.Other, new DateOnly(2027, 1, 7), "بند", 0, PaymentMethod.Cash, null, null),
            Guid.CreateVersion7()));
        Assert.Equal(BunyanError.InvalidRequest, zero.Error);

        var noDescription = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(
            new CreateExpenseRequest(null, ExpenseCategory.Other, new DateOnly(2027, 1, 7), "  ", 100, PaymentMethod.Cash, null, null),
            Guid.CreateVersion7()));
        Assert.Equal(BunyanError.InvalidRequest, noDescription.Error);
    }

    [Fact]
    public async Task Closed_project_and_missing_permission_are_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var admin = Admin(t);
        var project = await TestDb.Projects(db, admin).CreateAsync(new CreateProjectRequest(
            "PRJ-EXP2", "مشروع مغلق", "عميل", "C-8", new DateOnly(2027, 1, 1), 1_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));
        await TestDb.Projects(db, admin).SetStatusAsync(project.Id, ProjectStatus.Closed);

        var closed = await Assert.ThrowsAsync<BunyanException>(() => Service(db, admin).CreateAsync(
            new CreateExpenseRequest(project.Id, ExpenseCategory.Materials, new DateOnly(2027, 1, 9), "مواد", 100, PaymentMethod.Cash, null, null),
            Guid.CreateVersion7()));
        Assert.Equal(BunyanError.ProjectClosed, closed.Error);

        var reader = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ViewAccounting);
        var denied = await Assert.ThrowsAsync<BunyanException>(() => Service(db, reader).CreateAsync(
            new CreateExpenseRequest(null, ExpenseCategory.Admin, new DateOnly(2027, 1, 9), "إداري", 100, PaymentMethod.Cash, null, null),
            Guid.CreateVersion7()));
        Assert.Equal(BunyanError.NotAuthorized, denied.Error);
    }
}
