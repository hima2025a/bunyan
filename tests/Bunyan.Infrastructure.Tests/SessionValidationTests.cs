using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// الجلسة القائمة تُتحقق من القاعدة في كل طلب: تعطيل المستخدم أو تغيير كلمة مروره أو دوره
/// يُبطلها فورًا، والصلاحيات تُقرأ من الدور الحالي لا من الكوكي.
/// </summary>
public sealed class SessionValidationTests
{
    private static async Task<(Guid UserId, Guid CompanyId, Guid Stamp)> CreateUserAsync(
        TestDb t, BunyanDbContext db, string userName, Permission rolePermissions)
    {
        var roles = TestDb.Roles(db, t.Session);
        var role = await roles.CreateAsync(new CreateRoleRequest($"دور-{userName}", rolePermissions));

        var users = TestDb.Users(db, t.Session);
        var user = await users.CreateAsync(new CreateUserRequest(
            userName, "مستخدم الجلسة", "Session-User-2027!", role.Id));

        var stored = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        return (stored.Id, stored.CompanyId, stored.SecurityStamp);
    }

    [Fact]
    public async Task A_fresh_session_validates_and_carries_the_role_permissions()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (userId, companyId, stamp) = await CreateUserAsync(t, db, "session1", Permission.ViewAccounting);

        var check = await new SessionValidationService(db).ValidateAsync(userId, companyId, stamp);

        Assert.NotNull(check);
        Assert.Equal(Permission.ViewAccounting, check!.Permissions);
        Assert.Equal("مستخدم الجلسة", check.DisplayName);
    }

    [Fact]
    public async Task Disabling_the_user_invalidates_the_session()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (userId, companyId, stamp) = await CreateUserAsync(t, db, "session2", Permission.ViewAccounting);

        await TestDb.Users(db, t.Session).SetActiveAsync(userId, false);

        var check = await new SessionValidationService(db).ValidateAsync(userId, companyId, stamp);
        Assert.Null(check);
    }

    [Fact]
    public async Task Changing_the_password_invalidates_the_session()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (userId, companyId, stamp) = await CreateUserAsync(t, db, "session3", Permission.ViewAccounting);

        await TestDb.Users(db, t.Session).ResetPasswordAsync(new ResetPasswordRequest(userId, "Other-User-2027!"));

        Assert.Null(await new SessionValidationService(db).ValidateAsync(userId, companyId, stamp));
    }

    [Fact]
    public async Task Changing_the_role_invalidates_the_session_and_the_new_permissions_apply_after_login()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (userId, companyId, stamp) = await CreateUserAsync(t, db, "session4", Permission.ViewAccounting);

        var roles = TestDb.Roles(db, t.Session);
        var wider = await roles.CreateAsync(new CreateRoleRequest(
            "دور أوسع", Permission.ViewAccounting | Permission.PostDocuments));
        await TestDb.Users(db, t.Session).ChangeRoleAsync(userId, wider.Id);

        // الجلسة القديمة انتهت: بصمة الأمان تغيّرت.
        Assert.Null(await new SessionValidationService(db).ValidateAsync(userId, companyId, stamp));

        // وجلسة جديدة بدور جديد تحمل صلاحياته الحالية.
        var current = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        var check = await new SessionValidationService(db).ValidateAsync(userId, companyId, current.SecurityStamp);
        Assert.NotNull(check);
        Assert.True(check!.Permissions.HasFlag(Permission.PostDocuments));
    }

    [Fact]
    public async Task Changing_a_role_permissions_invalidates_its_members_sessions()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (userId, companyId, stamp) = await CreateUserAsync(t, db, "session5", Permission.ViewAccounting);

        var stored = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        await TestDb.Roles(db, t.Session).UpdatePermissionsAsync(
            stored.RoleId, Permission.ViewAccounting | Permission.CancelDocuments);

        Assert.Null(await new SessionValidationService(db).ValidateAsync(userId, companyId, stamp));
    }

    [Fact]
    public async Task A_locked_out_user_session_does_not_validate()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (userId, companyId, stamp) = await CreateUserAsync(t, db, "session6", Permission.ViewAccounting);

        var stored = await db.Users.SingleAsync(u => u.Id == userId);
        stored.LockoutEndUtc = DateTime.UtcNow.AddMinutes(10);
        await db.SaveChangesAsync();

        Assert.Null(await new SessionValidationService(db).ValidateAsync(userId, companyId, stamp));
    }

    [Fact]
    public async Task Signing_out_ends_every_session_of_the_user_on_every_device()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (userId, companyId, stamp) = await CreateUserAsync(t, db, "session7", Permission.ViewAccounting);

        var validator = new SessionValidationService(db);
        Assert.NotNull(await validator.ValidateAsync(userId, companyId, stamp));

        // الخروج من جهاز واحد: البصمة تتغيّر، فالكوكي على الجهاز الآخر تسقط أيضًا.
        await validator.RevokeAllAsync(userId);

        Assert.Null(await validator.ValidateAsync(userId, companyId, stamp));

        var refreshed = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        Assert.NotEqual(stamp, refreshed.SecurityStamp);
        Assert.NotNull(await validator.ValidateAsync(userId, companyId, refreshed.SecurityStamp));
    }

    [Fact]
    public async Task A_new_user_must_change_the_temporary_password_before_working()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var (userId, companyId, stamp) = await CreateUserAsync(t, db, "session8", Permission.ViewAccounting);

        var validator = new SessionValidationService(db);
        var before = await validator.ValidateAsync(userId, companyId, stamp);
        Assert.NotNull(before);
        Assert.True(before!.MustChangePassword);

        // تغيير كلمة المرور يرفع العلم ويغيّر البصمة، فتصدر جلسة جديدة بالبصمة الجديدة.
        var auth = TestDb.Auth(db, t.Session);
        var changed = await auth.ChangePasswordAsync(new ChangePasswordRequest(userId, "Session-User-2027!", "Session-User-2028!"));
        Assert.True(changed.Success);

        var after = await validator.ValidateAsync(userId, companyId, changed.SecurityStamp);
        Assert.NotNull(after);
        Assert.False(after!.MustChangePassword);

        // والبصمة القديمة سقطت.
        Assert.Null(await validator.ValidateAsync(userId, companyId, stamp));
    }
}
