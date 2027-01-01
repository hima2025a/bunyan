using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>الدفعات المقدمة والمحتجزات: كل حركة مستند وقيد، والأرصدة تُجمَّع لكل مشروع وجهة.</summary>
public sealed class FinanceMovementTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static async Task<Guid> ProjectAsync(TestDb t, UserSession session)
    {
        await using var db = t.NewContext();
        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-FIN", "مشروع الحركات", "عميل", "C-3", new DateOnly(2027, 1, 1), 7_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));
        return project.Id;
    }

    private static FinanceMovementService Service(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    [Theory]
    [InlineData(MovementType.ClientAdvanceReceived, "ADVREC")]
    [InlineData(MovementType.PayeeAdvancePaid, "ADVPAY")]
    [InlineData(MovementType.ClientRetentionReceived, "RETREC")]
    [InlineData(MovementType.PayeeRetentionReleased, "RETPAY")]
    public async Task Every_movement_posts_a_balanced_document(MovementType type, string docType)
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);
        var service = Service(db, session);

        var movement = await service.CreateAsync(new CreateMovementRequest(
            projectId, type, "جهة الحركة", new DateOnly(2027, 1, 15), 50_000_00L, "دفعة"), Guid.CreateVersion7());

        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == movement.DocumentId);
        Assert.Equal(docType, document.DocType);

        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();
        Assert.Equal(50_000_00L, lines.Sum(l => l.Debit));
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));

        Assert.Contains(await db.AuditEntries.AsNoTracking().ToListAsync(), e => e.Action == AuditAction.MovementCreated);
    }

    [Fact]
    public async Task Invalid_movements_are_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);
        var service = Service(db, session);

        var zero = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(new CreateMovementRequest(
            projectId, MovementType.ClientAdvanceReceived, "عميل", new DateOnly(2027, 1, 15), 0, null), Guid.CreateVersion7()));
        Assert.Equal(BunyanError.InvalidRequest, zero.Error);

        var noParty = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(new CreateMovementRequest(
            projectId, MovementType.PayeeAdvancePaid, "  ", new DateOnly(2027, 1, 15), 100, null), Guid.CreateVersion7()));
        Assert.Equal(BunyanError.InvalidRequest, noParty.Error);
    }

    [Fact]
    public async Task Balances_aggregate_per_party_and_type()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);
        var service = Service(db, session);

        await service.CreateAsync(new CreateMovementRequest(projectId, MovementType.PayeeAdvancePaid,
            "مقاول النجارة", new DateOnly(2027, 1, 5), 100_000_00L, null), Guid.CreateVersion7());
        await service.CreateAsync(new CreateMovementRequest(projectId, MovementType.PayeeAdvancePaid,
            "مقاول النجارة", new DateOnly(2027, 2, 5), 40_000_00L, null), Guid.CreateVersion7());
        await service.CreateAsync(new CreateMovementRequest(projectId, MovementType.ClientAdvanceReceived,
            "شركة النيل", new DateOnly(2027, 1, 6), 300_000_00L, null), Guid.CreateVersion7());

        var balances = await service.BalancesAsync(projectId);
        var payee = balances.Single(b => b.Type == MovementType.PayeeAdvancePaid && b.PartyName == "مقاول النجارة");
        Assert.Equal(140_000_00L, payee.Total);
        Assert.Equal(2, payee.Count);

        var client = balances.Single(b => b.Type == MovementType.ClientAdvanceReceived);
        Assert.Equal(300_000_00L, client.Total);
    }

    [Fact]
    public async Task Posting_permission_and_closed_project_are_enforced()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var admin = Admin(t);
        var projectId = await ProjectAsync(t, admin);

        var reader = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ViewAccounting);
        var denied = await Assert.ThrowsAsync<BunyanException>(() => Service(db, reader).CreateAsync(
            new CreateMovementRequest(projectId, MovementType.ClientAdvanceReceived, "عميل", new DateOnly(2027, 1, 5), 100, null),
            Guid.CreateVersion7()));
        Assert.Equal(BunyanError.NotAuthorized, denied.Error);

        await TestDb.Projects(db, admin).SetStatusAsync(projectId, ProjectStatus.Closed);
        var closed = await Assert.ThrowsAsync<BunyanException>(() => Service(db, admin).CreateAsync(
            new CreateMovementRequest(projectId, MovementType.ClientAdvanceReceived, "عميل", new DateOnly(2027, 1, 5), 100, null),
            Guid.CreateVersion7()));
        Assert.Equal(BunyanError.ProjectClosed, closed.Error);
    }
}
