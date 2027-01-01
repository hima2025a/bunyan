using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>الرواتب: مسير شهري واحد، يُرحَّل بقيد يوزّع الأجور على المشروعات ويُثبت المستحق والاستقطاعات.</summary>
public sealed class PayrollTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static PayrollService Service(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    [Fact]
    public async Task Payroll_run_posts_labour_cost_split_by_project()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var service = Service(db, session);

        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-PAYROLL", "مشروع الرواتب", "عميل", "C-11", new DateOnly(2027, 1, 1), 3_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var worker = await service.CreateEmployeeAsync(new CreateEmployeeRequest("EMP-1", "عامل موقع", "نجار", 6_000_00L));
        var office = await service.CreateEmployeeAsync(new CreateEmployeeRequest("EMP-2", "محاسب", "إداري", 8_000_00L));

        var run = await service.CreateRunAsync(new CreatePayrollRequest(2027, 1, "رواتب يناير",
        [
            new PayrollLineInput(worker.Id, project.Id, 500_00L, 200_00L),
            new PayrollLineInput(office.Id, null, 0, 1_000_00L),
        ]));

        Assert.Equal(14_500_00L, run.GrossTotal);      // (6000+500) + (8000+0)
        Assert.Equal(1_200_00L, run.DeductionsTotal);
        Assert.Equal(13_300_00L, run.NetTotal);

        var posted = await service.PostAsync(run.Id, Guid.CreateVersion7());
        Assert.Equal(PayrollStatus.Posted, posted.Status);

        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == posted.DocumentId);
        Assert.Equal("PAYROLL", document.DocType);

        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();

        Assert.Equal(14_500_00L, lines.Sum(l => l.Debit));
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));

        var onProject = lines.Single(l => l.Debit > 0 && l.ProjectId == project.Id);
        Assert.Equal(6_500_00L, onProject.Debit);
        Assert.Contains(lines, l => l.Debit == 8_000_00L && l.ProjectId == null);   // الإداري بلا مشروع
    }

    [Fact]
    public async Task Duplicate_month_and_posting_twice_are_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var service = Service(db, session);
        var worker = await service.CreateEmployeeAsync(new CreateEmployeeRequest("EMP-1", "عامل", "نجار", 5_000_00L));

        var run = await service.CreateRunAsync(new CreatePayrollRequest(2027, 2, null,
            [new PayrollLineInput(worker.Id, null, 0, 0)]));

        var duplicate = await Assert.ThrowsAsync<BunyanException>(() => service.CreateRunAsync(
            new CreatePayrollRequest(2027, 2, null, [new PayrollLineInput(worker.Id, null, 0, 0)])));
        Assert.Equal(BunyanError.InvalidRequest, duplicate.Error);

        await service.PostAsync(run.Id, Guid.CreateVersion7());
        var again = await Assert.ThrowsAsync<BunyanException>(() => service.PostAsync(run.Id, Guid.CreateVersion7()));
        Assert.Equal(BunyanError.DuplicateOperation, again.Error);
    }

    [Fact]
    public async Task Invalid_payroll_inputs_and_permissions_are_enforced()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var service = Service(db, session);
        var worker = await service.CreateEmployeeAsync(new CreateEmployeeRequest("EMP-1", "عامل", "نجار", 5_000_00L));

        var badMonth = await Assert.ThrowsAsync<BunyanException>(() => service.CreateRunAsync(
            new CreatePayrollRequest(2027, 13, null, [new PayrollLineInput(worker.Id, null, 0, 0)])));
        Assert.Equal(BunyanError.InvalidRequest, badMonth.Error);

        var negativeNet = await Assert.ThrowsAsync<BunyanException>(() => service.CreateRunAsync(
            new CreatePayrollRequest(2027, 3, null, [new PayrollLineInput(worker.Id, null, 0, 9_000_00L)])));
        Assert.Equal(BunyanError.InvalidRequest, negativeNet.Error);

        var reader = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ViewAccounting);
        var denied = await Assert.ThrowsAsync<BunyanException>(() => Service(db, reader).CreateRunAsync(
            new CreatePayrollRequest(2027, 4, null, [new PayrollLineInput(worker.Id, null, 0, 0)])));
        Assert.Equal(BunyanError.NotAuthorized, denied.Error);
    }
}
