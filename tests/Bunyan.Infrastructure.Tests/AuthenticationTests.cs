using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>تسجيل الدخول المحلي: التحقق، القفل بعد المحاولات الفاشلة، وتغيير كلمة المرور.</summary>
public sealed class AuthenticationTests
{
    private const string UserName = "admin";
    private const string Password = "Bunyan-Admin-2027";

    private static async Task<TestDb> WithAdministratorAsync()
    {
        var t = await TestDb.CreateBareAsync();
        await using var db = t.NewContext();
        var setup = new SetupService(db, new PasswordHasher(iterations: 10_000));
        await setup.CompleteAsync(new SetupRequest(
            "شركة البنيان", "EG", "EGP", UserName, "مدير النظام", Password, Password));
        return t;
    }

    private static (AuthenticationService Service, UserSession Session) Auth(BunyanDbContext db) =>
        (new AuthenticationService(db, new PasswordHasher(iterations: 10_000), new UserSession()),
            new UserSession());

    [Fact]
    public async Task Correct_password_signs_in_with_the_administrator_permissions()
    {
        await using var t = await WithAdministratorAsync();
        await using var db = t.NewContext();
        var session = new UserSession();
        var service = new AuthenticationService(db, new PasswordHasher(iterations: 10_000), session);

        var result = await service.SignInAsync(new SignInRequest(UserName, Password));

        Assert.True(result.Success);
        Assert.Equal(Permission.Administrator, result.Permissions);
        Assert.True(session.IsAuthenticated);
        Assert.True(session.Has(Permission.PostDocuments));
        Assert.NotNull((await db.Users.SingleAsync()).LastSignInUtc);
    }

    [Fact]
    public async Task User_name_is_case_insensitive()
    {
        await using var t = await WithAdministratorAsync();
        await using var db = t.NewContext();
        var service = new AuthenticationService(db, new PasswordHasher(iterations: 10_000), new UserSession());

        var result = await service.SignInAsync(new SignInRequest("  ADMIN ", Password));

        Assert.True(result.Success);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_user_are_both_invalid_credentials()
    {
        await using var t = await WithAdministratorAsync();
        await using var db = t.NewContext();
        var service = new AuthenticationService(db, new PasswordHasher(iterations: 10_000), new UserSession());

        Assert.Equal(AuthFailure.InvalidCredentials,
            (await service.SignInAsync(new SignInRequest(UserName, "Wrong-Password-1"))).Failure);
        Assert.Equal(AuthFailure.InvalidCredentials,
            (await service.SignInAsync(new SignInRequest("nobody", Password))).Failure);
    }

    [Fact]
    public async Task Five_failures_lock_the_account_even_for_the_correct_password()
    {
        await using var t = await WithAdministratorAsync();

        for (var attempt = 1; attempt <= AuthenticationService.MaxFailedAccess; attempt++)
        {
            await using var db = t.NewContext();
            var service = new AuthenticationService(db, new PasswordHasher(iterations: 10_000), new UserSession());
            var result = await service.SignInAsync(new SignInRequest(UserName, "Wrong-Password-1"));

            var expected = attempt < AuthenticationService.MaxFailedAccess
                ? AuthFailure.InvalidCredentials
                : AuthFailure.LockedOut;
            Assert.Equal(expected, result.Failure);
        }

        await using var locked = t.NewContext();
        var lockedService = new AuthenticationService(locked, new PasswordHasher(iterations: 10_000), new UserSession());
        Assert.Equal(AuthFailure.LockedOut,
            (await lockedService.SignInAsync(new SignInRequest(UserName, Password))).Failure);
    }

    [Fact]
    public async Task Inactive_user_cannot_sign_in()
    {
        await using var t = await WithAdministratorAsync();
        await using (var db = t.NewContext())
        {
            var user = await db.Users.SingleAsync();
            user.IsActive = false;
            await db.SaveChangesAsync();
        }

        await using var next = t.NewContext();
        var service = new AuthenticationService(next, new PasswordHasher(iterations: 10_000), new UserSession());

        Assert.Equal(AuthFailure.Inactive,
            (await service.SignInAsync(new SignInRequest(UserName, Password))).Failure);
    }

    [Fact]
    public async Task Password_change_requires_the_current_password_and_policy()
    {
        await using var t = await WithAdministratorAsync();
        await using var db = t.NewContext();
        var user = await db.Users.SingleAsync();
        var service = new AuthenticationService(db, new PasswordHasher(iterations: 10_000), new UserSession());

        var wrongCurrent = await Assert.ThrowsAsync<BunyanException>(() => service.ChangePasswordAsync(
            new ChangePasswordRequest(user.Id, "Not-My-Password-1", "Bunyan-Admin-2028")));
        Assert.Equal(BunyanError.InvalidCredentials, wrongCurrent.Error);

        var weak = await Assert.ThrowsAsync<BunyanException>(() => service.ChangePasswordAsync(
            new ChangePasswordRequest(user.Id, Password, "short")));
        Assert.Equal(BunyanError.WeakPassword, weak.Error);

        var changed = await service.ChangePasswordAsync(
            new ChangePasswordRequest(user.Id, Password, "Bunyan-Admin-2028"));
        Assert.True(changed.Success);
    }

    [Fact]
    public async Task Old_password_stops_working_after_a_change()
    {
        await using var t = await WithAdministratorAsync();
        await using (var db = t.NewContext())
        {
            var user = await db.Users.SingleAsync();
            await new AuthenticationService(db, new PasswordHasher(iterations: 10_000), new UserSession())
                .ChangePasswordAsync(new ChangePasswordRequest(user.Id, Password, "Bunyan-Admin-2028"));
        }

        await using var next = t.NewContext();
        var service = new AuthenticationService(next, new PasswordHasher(iterations: 10_000), new UserSession());

        Assert.Equal(AuthFailure.InvalidCredentials,
            (await service.SignInAsync(new SignInRequest(UserName, Password))).Failure);
        Assert.True((await service.SignInAsync(new SignInRequest(UserName, "Bunyan-Admin-2028"))).Success);
    }

    [Fact]
    public async Task Sign_out_clears_the_session()
    {
        await using var t = await WithAdministratorAsync();
        await using var db = t.NewContext();
        var session = new UserSession();
        var service = new AuthenticationService(db, new PasswordHasher(iterations: 10_000), session);
        await service.SignInAsync(new SignInRequest(UserName, Password));

        await service.SignOutAsync();

        Assert.False(session.IsAuthenticated);
        Assert.Null(session.UserId);
        Assert.Equal(Permission.None, session.Permissions);
    }

    /// <summary>لا صلاحية = لا تنفيذ: طبقة Application ترفض قبل أي عملية.</summary>
    [Fact]
    public void Authorizer_blocks_anonymous_and_unprivileged_users()
    {
        var session = new UserSession();
        var authorizer = new Authorizer(session);

        var anonymous = Assert.Throws<BunyanException>(() => authorizer.Ensure(Permission.PostDocuments));
        Assert.Equal(BunyanError.NotAuthenticated, anonymous.Error);

        session.SignIn(new AppUser { DisplayName = "مطّلع" }, Permission.ViewAccounting);
        var denied = Assert.Throws<BunyanException>(() => authorizer.Ensure(Permission.PostDocuments));
        Assert.Equal(BunyanError.NotAuthorized, denied.Error);

        authorizer.Ensure(Permission.ViewAccounting);
    }
}
