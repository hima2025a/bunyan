using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>إدارة المستخدمين: الصلاحية، إنشاء الحسابات، إعادة كلمة المرور، التعطيل، وحماية آخر مدير.</summary>
public sealed class UserManagementTests
{
    private static UserManagementService Service(BunyanDbContext db, IUserContext session) =>
        new(db, new Authorizer(session), session, new PasswordHasher(iterations: 10_000));

    private static UserSession SessionFor(TestDb t, Permission permissions = Permission.Administrator) =>
        TestDb.SessionFor(t.AdministratorId, t.CompanyA, permissions);

    [Fact]
    public async Task Listing_requires_manage_users_permission()
    {
        await using var t = await TestDb.CreateAsync();

        await using (var db = t.NewContext())
            Assert.Equal(BunyanError.NotAuthenticated,
                (await Assert.ThrowsAsync<BunyanException>(() => Service(db, new UserSession()).ListAsync())).Error);

        await using (var db = t.NewContext())
        {
            var viewer = SessionFor(t, Permission.ViewAccounting);
            Assert.Equal(BunyanError.NotAuthorized,
                (await Assert.ThrowsAsync<BunyanException>(() => Service(db, viewer).ListAsync())).Error);
        }
    }

    [Fact]
    public async Task Administrator_can_create_a_user_who_can_then_sign_in()
    {
        await using var t = await TestDb.CreateAsync();
        var accountantRoleId = await RoleIdAsync(t, Role.Accountant(t.CompanyA).Name);

        await using (var db = t.NewContext())
        {
            var created = await Service(db, SessionFor(t)).CreateAsync(new CreateUserRequest(
                "sara", "سارة", "Sara-Strong-2027", accountantRoleId));

            Assert.Equal("sara", created.UserName);
            Assert.True(created.IsActive);
            Assert.Equal(t.CompanyA, (await db.Users.SingleAsync(u => u.Id == created.Id)).CompanyId);
        }

        await using var next = t.NewContext();
        var session = new UserSession();
        var auth = new AuthenticationService(next, new PasswordHasher(iterations: 10_000), session);

        var result = await auth.SignInAsync(new SignInRequest("sara", "Sara-Strong-2027"));
        Assert.True(result.Success);
        Assert.True(session.Has(Permission.PostDocuments));
        Assert.False(session.Has(Permission.ManageUsers));
    }

    [Fact]
    public async Task Duplicate_user_name_is_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        var roleId = await RoleIdAsync(t, Role.Viewer(t.CompanyA).Name);
        await using var db = t.NewContext();

        var failure = await Assert.ThrowsAsync<BunyanException>(() => Service(db, SessionFor(t))
            .CreateAsync(new CreateUserRequest("ADMIN", "مكرر", "Viewer-Pass-2027", roleId)));

        Assert.Equal(BunyanError.UserNameTaken, failure.Error);
    }

    [Fact]
    public async Task Weak_password_is_rejected_when_creating_a_user()
    {
        await using var t = await TestDb.CreateAsync();
        var roleId = await RoleIdAsync(t, Role.Viewer(t.CompanyA).Name);
        await using var db = t.NewContext();

        var failure = await Assert.ThrowsAsync<BunyanException>(() => Service(db, SessionFor(t))
            .CreateAsync(new CreateUserRequest("omar", "عمر", "short", roleId)));

        Assert.Equal(BunyanError.WeakPassword, failure.Error);
    }

    [Fact]
    public async Task Reset_password_replaces_the_old_one()
    {
        await using var t = await TestDb.CreateAsync();
        var roleId = await RoleIdAsync(t, Role.Viewer(t.CompanyA).Name);
        Guid userId;

        await using (var db = t.NewContext())
            userId = (await Service(db, SessionFor(t))
                .CreateAsync(new CreateUserRequest("nada", "ندى", "Nada-Pass-2027", roleId))).Id;

        await using (var db = t.NewContext())
            await Service(db, SessionFor(t)).ResetPasswordAsync(new ResetPasswordRequest(userId, "Nada-Pass-2028"));

        await using var next = t.NewContext();
        var auth = new AuthenticationService(next, new PasswordHasher(iterations: 10_000), new UserSession());
        Assert.Equal(AuthFailure.InvalidCredentials,
            (await auth.SignInAsync(new SignInRequest("nada", "Nada-Pass-2027"))).Failure);
        Assert.True((await auth.SignInAsync(new SignInRequest("nada", "Nada-Pass-2028"))).Success);
    }

    [Fact]
    public async Task Deactivated_user_cannot_sign_in()
    {
        await using var t = await TestDb.CreateAsync();
        var roleId = await RoleIdAsync(t, Role.Viewer(t.CompanyA).Name);
        Guid userId;

        await using (var db = t.NewContext())
            userId = (await Service(db, SessionFor(t))
                .CreateAsync(new CreateUserRequest("hany", "هاني", "Hany-Pass-2027", roleId))).Id;

        await using (var db = t.NewContext())
            await Service(db, SessionFor(t)).SetActiveAsync(userId, false);

        await using var next = t.NewContext();
        var auth = new AuthenticationService(next, new PasswordHasher(iterations: 10_000), new UserSession());
        Assert.Equal(AuthFailure.Inactive,
            (await auth.SignInAsync(new SignInRequest("hany", "Hany-Pass-2027"))).Failure);
    }

    /// <summary>تعطيل آخر مدير نظام يقفل النظام على نفسه، فيُرفض.</summary>
    [Fact]
    public async Task Last_administrator_cannot_be_deactivated_or_demoted()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(db, SessionFor(t));

        var deactivate = await Assert.ThrowsAsync<BunyanException>(
            () => service.SetActiveAsync(t.AdministratorId, false));
        Assert.Equal(BunyanError.InvalidRequest, deactivate.Error);

        var viewerRoleId = await RoleIdAsync(t, Role.Viewer(t.CompanyA).Name);
        var demote = await Assert.ThrowsAsync<BunyanException>(
            () => service.ChangeRoleAsync(t.AdministratorId, viewerRoleId));
        Assert.Equal(BunyanError.InvalidRequest, demote.Error);

        Assert.True((await db.Users.SingleAsync(u => u.Id == t.AdministratorId)).IsActive);
    }

    [Fact]
    public async Task A_second_administrator_makes_demotion_possible()
    {
        await using var t = await TestDb.CreateAsync();
        var adminRoleId = await RoleIdAsync(t, Role.Administrator(t.CompanyA).Name);
        var viewerRoleId = await RoleIdAsync(t, Role.Viewer(t.CompanyA).Name);

        await using var db = t.NewContext();
        var service = Service(db, SessionFor(t));
        var second = await service.CreateAsync(new CreateUserRequest("admin2", "مدير ثانٍ", "Second-Admin-2027", adminRoleId));

        await service.ChangeRoleAsync(t.AdministratorId, viewerRoleId);

        var demoted = await db.Users.SingleAsync(u => u.Id == t.AdministratorId);
        Assert.Equal(viewerRoleId, demoted.RoleId);
        Assert.Equal(adminRoleId, (await db.Users.SingleAsync(u => u.Id == second.Id)).RoleId);
    }

    private static async Task<Guid> RoleIdAsync(TestDb t, string roleName)
    {
        await using var db = t.NewContext();
        return (await db.Roles.AsNoTracking()
            .SingleAsync(r => r.CompanyId == t.CompanyA && r.Name == roleName)).Id;
    }
}
