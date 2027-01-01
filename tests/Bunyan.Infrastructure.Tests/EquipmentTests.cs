using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>المعدات: تشغيل على مشروع يُحمَّل على تكلفة المعدات، والمستأجرة تُقابَل بدائنون والمملوكة بتشغيل داخلي.</summary>
public sealed class EquipmentTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static EquipmentService Service(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    private static async Task<(Guid ProjectId, Guid OwnedId, Guid RentedId)> SeedAsync(BunyanDbContext db, UserSession session)
    {
        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-EQ", "مشروع المعدات", "عميل", "C-10", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));
        var service = Service(db, session);
        var owned = await service.CreateAsync(new CreateEquipmentRequest("EQ-1", "لودر", false, 300_00L));
        var rented = await service.CreateAsync(new CreateEquipmentRequest("EQ-2", "ونش مستأجر", true, 500_00L));
        return (project.Id, owned.Id, rented.Id);
    }

    [Fact]
    public async Task Owned_equipment_usage_posts_cost_against_internal_recovery()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var (projectId, ownedId, _) = await SeedAsync(db, session);
        var service = Service(db, session);

        var usage = await service.RecordUsageAsync(new CreateEquipmentUsageRequest(
            ownedId, projectId, new DateOnly(2027, 1, 12), 8, null), Guid.CreateVersion7());

        Assert.Equal(2_400_00L, usage.Amount);   // 8 ساعات × 300

        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == usage.DocumentId);
        Assert.Equal("EQOWN", document.DocType);

        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();
        Assert.Equal(2_400_00L, lines.Sum(l => l.Debit));
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));

        var recovery = await db.Accounts.AsNoTracking().SingleAsync(a => a.CompanyId == t.CompanyA && a.Code == "5150");
        Assert.Equal(2_400_00L, lines.Single(l => l.AccountId == recovery.Id).Credit);
    }

    [Fact]
    public async Task Rented_equipment_usage_posts_cost_against_payable()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var (projectId, _, rentedId) = await SeedAsync(db, session);
        var service = Service(db, session);

        var usage = await service.RecordUsageAsync(new CreateEquipmentUsageRequest(
            rentedId, projectId, new DateOnly(2027, 1, 13), 4.5m, "نصف يوم"), Guid.CreateVersion7());

        Assert.Equal(2_250_00L, usage.Amount);   // 4.5 × 500

        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == usage.DocumentId);
        Assert.Equal("EQRENT", document.DocType);

        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();
        var payable = await db.Accounts.AsNoTracking().SingleAsync(a => a.CompanyId == t.CompanyA && a.Code == "2110");
        Assert.Equal(2_250_00L, lines.Single(l => l.AccountId == payable.Id).Credit);
    }

    [Fact]
    public async Task Totals_group_by_project_and_invalid_usage_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var (projectId, ownedId, _) = await SeedAsync(db, session);
        var service = Service(db, session);

        await service.RecordUsageAsync(new CreateEquipmentUsageRequest(ownedId, projectId, new DateOnly(2027, 1, 12), 2, null), Guid.CreateVersion7());
        await service.RecordUsageAsync(new CreateEquipmentUsageRequest(ownedId, projectId, new DateOnly(2027, 1, 13), 3, null), Guid.CreateVersion7());

        var totals = await service.TotalsAsync();
        var row = totals.Single();
        Assert.Equal(5m, row.Hours);
        Assert.Equal(1_500_00L, row.Total);

        var zeroHours = await Assert.ThrowsAsync<BunyanException>(() => service.RecordUsageAsync(
            new CreateEquipmentUsageRequest(ownedId, projectId, new DateOnly(2027, 1, 14), 0, null), Guid.CreateVersion7()));
        Assert.Equal(BunyanError.InvalidRequest, zeroHours.Error);

        var duplicate = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(
            new CreateEquipmentRequest("EQ-1", "لودر آخر", false, 100)));
        Assert.Equal(BunyanError.InvalidRequest, duplicate.Error);

        var reader = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ViewAccounting);
        var denied = await Assert.ThrowsAsync<BunyanException>(() => Service(db, reader).RecordUsageAsync(
            new CreateEquipmentUsageRequest(ownedId, projectId, new DateOnly(2027, 1, 14), 1, null), Guid.CreateVersion7()));
        Assert.Equal(BunyanError.NotAuthorized, denied.Error);
    }
}
