using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>المشروع هو مركز النظام: يُنشأ ويُعدّل بحالة مضبوطة، ويُقفل فلا يُعدّل.</summary>
public sealed class ProjectTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static CreateProjectRequest Valid(string code = "PRJ-001") => new(
        code, "برج المعادي", "شركة النيل", "C-77", new DateOnly(2027, 1, 1), 12_000_000_00L,
        new DateOnly(2027, 2, 1), new DateOnly(2028, 2, 1), "ملاحظة");

    [Fact]
    public async Task Creating_a_project_records_it_and_audits()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = TestDb.Projects(db, Admin(t));

        var created = await service.CreateAsync(Valid());

        Assert.Equal("PRJ-001", created.Code);
        Assert.Equal(ProjectStatus.Planned, created.Status);
        Assert.Equal(12_000_000_00L, created.ContractValue);
        var list = await service.ListAsync();
        Assert.Contains(list, p => p.Id == created.Id && p.Name == "برج المعادي");
        Assert.Contains(await db.AuditEntries.AsNoTracking().ToListAsync(), e => e.Action == AuditAction.ProjectCreated);
    }

    [Fact]
    public async Task Invalid_projects_are_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = TestDb.Projects(db, Admin(t));
        await service.CreateAsync(Valid());

        var duplicate = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(Valid()));
        Assert.Equal(BunyanError.InvalidRequest, duplicate.Error);

        var emptyName = await Assert.ThrowsAsync<BunyanException>(
            () => service.CreateAsync(Valid("PRJ-002") with { Name = " " }));
        Assert.Equal(BunyanError.InvalidRequest, emptyName.Error);

        var negative = await Assert.ThrowsAsync<BunyanException>(
            () => service.CreateAsync(Valid("PRJ-003") with { ContractValue = -1 }));
        Assert.Equal(BunyanError.InvalidRequest, negative.Error);

        var badDates = await Assert.ThrowsAsync<BunyanException>(
            () => service.CreateAsync(Valid("PRJ-004") with
            {
                StartDate = new DateOnly(2028, 1, 1),
                PlannedEndDate = new DateOnly(2027, 1, 1),
            }));
        Assert.Equal(BunyanError.InvalidRequest, badDates.Error);
    }

    [Fact]
    public async Task Updating_a_closed_project_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = TestDb.Projects(db, Admin(t));
        var project = await service.CreateAsync(Valid());

        await service.SetStatusAsync(project.Id, ProjectStatus.Running);
        await service.SetStatusAsync(project.Id, ProjectStatus.Closed);

        var refused = await Assert.ThrowsAsync<BunyanException>(() => service.UpdateAsync(project.Id,
            new UpdateProjectRequest("اسم جديد", "عميل", "C-1", null, 5, null, null, null)));
        Assert.Equal(BunyanError.ProjectClosed, refused.Error);
    }

    [Fact]
    public async Task Status_moves_follow_the_allowed_transitions()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = TestDb.Projects(db, Admin(t));
        var project = await service.CreateAsync(Valid());

        await service.SetStatusAsync(project.Id, ProjectStatus.Suspended);
        await service.SetStatusAsync(project.Id, ProjectStatus.Running);
        await service.SetStatusAsync(project.Id, ProjectStatus.Closed);

        var backwards = await Assert.ThrowsAsync<BunyanException>(
            () => service.SetStatusAsync(project.Id, ProjectStatus.Running));
        Assert.Equal(BunyanError.ProjectClosed, backwards.Error);

        Assert.Equal(3, await db.AuditEntries.CountAsync(e => e.Action == AuditAction.ProjectStatusChanged));
        Assert.True(await db.AuditEntries.AnyAsync(e => e.Action == AuditAction.ProjectUpdated)
            == false);
    }

    [Fact]
    public async Task Permissions_are_enforced()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var viewer = TestDb.Projects(db, TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ViewAccounting));
        var denied = await Assert.ThrowsAsync<BunyanException>(() => viewer.CreateAsync(Valid()));
        Assert.Equal(BunyanError.NotAuthorized, denied.Error);
        Assert.Empty(await viewer.ListAsync());

        var manager = TestDb.Projects(db, TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ManageMasterData));
        var project = await manager.CreateAsync(Valid());
        Assert.Equal("PRJ-001", project.Code);
    }

    [Fact]
    public async Task Projects_of_another_company_are_invisible()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var other = TestDb.Projects(db, Admin(t));

        Assert.DoesNotContain(await other.ListAsync(), p => p.Id == t.ProjectB);

        var hidden = await Assert.ThrowsAsync<BunyanException>(() => other.UpdateAsync(t.ProjectB,
            new UpdateProjectRequest("x", "y", "z", null, 1, null, null, null)));
        Assert.Equal(BunyanError.NotFound, hidden.Error);
    }
}
