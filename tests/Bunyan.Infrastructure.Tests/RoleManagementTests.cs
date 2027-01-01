using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>إدارة الأدوار: أدوار النظام ثابتة، والمخصّصة تُنشأ وتُعدّل وتُحذف بضوابط.</summary>
public sealed class RoleManagementTests
{
    private static RoleManagementService Service(BunyanDbContext db, IUserContext session) => TestDb.Roles(db, session);

    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    [Fact]
    public async Task Creating_a_custom_role_is_recorded_and_listed()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var created = await Service(db, Admin(t)).CreateAsync(
            new CreateRoleRequest("مراجع", Permission.ViewAccounting | Permission.ViewAuditLog));

        Assert.False(created.IsSystem);
        var roles = await Service(db, Admin(t)).ListAsync();
        Assert.Contains(roles, r => r.Id == created.Id && r.Name == "مراجع");
        Assert.Contains(await db.AuditEntries.AsNoTracking().ToListAsync(), e => e.Action == AuditAction.RoleCreated);
    }

    [Fact]
    public async Task Duplicate_role_name_and_empty_permissions_are_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(db, Admin(t));

        var duplicate = await Assert.ThrowsAsync<BunyanException>(
            () => service.CreateAsync(new CreateRoleRequest(Role.Viewer(t.CompanyA).Name, Permission.ViewAccounting)));
        Assert.Equal(BunyanError.InvalidRequest, duplicate.Error);

        var empty = await Assert.ThrowsAsync<BunyanException>(
            () => service.CreateAsync(new CreateRoleRequest("بلا صلاحيات", Permission.None)));
        Assert.Equal(BunyanError.InvalidRequest, empty.Error);
    }

    [Fact]
    public async Task Custom_role_permissions_can_change_and_take_effect()
    {
        await using var t = await TestDb.CreateAsync();
        Guid roleId;
        await using (var db = t.NewContext())
        {
            var created = await Service(db, Admin(t)).CreateAsync(
                new CreateRoleRequest("محدود", Permission.ViewAccounting));
            roleId = created.Id;

            await Service(db, Admin(t)).UpdatePermissionsAsync(roleId,
                Permission.ViewAccounting | Permission.PostDocuments);
        }

        await using var check = t.NewContext();
        var role = await check.Roles.AsNoTracking().SingleAsync(r => r.Id == roleId);
        Assert.True((role.Permissions & Permission.PostDocuments) == Permission.PostDocuments);
        Assert.Contains(await check.AuditEntries.AsNoTracking().ToListAsync(), e => e.Action == AuditAction.RoleUpdated);
    }

    [Fact]
    public async Task System_roles_cannot_be_edited_or_deleted()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(db, Admin(t));
        var adminRoleId = await db.Roles.Where(r => r.Name == Role.Administrator(t.CompanyA).Name)
            .Select(r => r.Id).SingleAsync();

        var edit = await Assert.ThrowsAsync<BunyanException>(
            () => service.UpdatePermissionsAsync(adminRoleId, Permission.ViewAccounting));
        Assert.Equal(BunyanError.InvalidRequest, edit.Error);

        var delete = await Assert.ThrowsAsync<BunyanException>(() => service.DeleteAsync(adminRoleId));
        Assert.Equal(BunyanError.InvalidRequest, delete.Error);
    }

    [Fact]
    public async Task Custom_role_in_use_cannot_be_deleted_but_an_unused_one_can()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(db, Admin(t));
        var admin = Admin(t);
        var users = TestDb.Users(db, admin);

        var used = await service.CreateAsync(new CreateRoleRequest("مستخدم", Permission.ViewAccounting));
        var unused = await service.CreateAsync(new CreateRoleRequest("غير مستخدم", Permission.ViewAccounting));
        await users.CreateAsync(new CreateUserRequest("roleuser", "مستخدم بدور", "Role-User-2027", used.Id));

        var blocked = await Assert.ThrowsAsync<BunyanException>(() => service.DeleteAsync(used.Id));
        Assert.Equal(BunyanError.InvalidRequest, blocked.Error);

        await service.DeleteAsync(unused.Id);
        Assert.DoesNotContain(await service.ListAsync(), r => r.Id == unused.Id);
    }

    [Fact]
    public async Task Role_management_requires_manage_users()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var viewer = TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.ViewAccounting);

        var denied = await Assert.ThrowsAsync<BunyanException>(
            () => Service(db, viewer).CreateAsync(new CreateRoleRequest("ممنوع", Permission.ViewAccounting)));
        Assert.Equal(BunyanError.NotAuthorized, denied.Error);
    }
}
