using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// تسجيل الدخول محليًا: كلمة المرور تُتحقق من بصمة PBKDF2، ولا تُقارن نصًّا.
/// بعد خمس محاولات فاشلة يُقفل الحساب 15 دقيقة. لا توجد كلمة مرور افتراضية في أي مكان.
/// </summary>
public sealed class AuthenticationService(
    BunyanDbContext db, IPasswordHasher hasher, IUserContext session, IAuditLog audit)
    : IAuthenticationService
{
    public const int MaxFailedAccess = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    // بصمة وهمية لموازنة زمن الرفض حين لا يوجد المستخدم.
    private static readonly string DummyHash = new PasswordHasher().Hash("bunyan-dummy-password-1");

    public async Task<AuthResult> SignInAsync(SignInRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrEmpty(request.Password))
            return AuthResult.Fail(AuthFailure.InvalidCredentials);

        var normalized = AppUser.Normalize(request.UserName);
        var user = await db.Users.Include(u => u.Role)
            .SingleOrDefaultAsync(u => u.NormalizedUserName == normalized, ct);

        if (user is null)
        {
            hasher.Verify(DummyHash, request.Password);
            await audit.RecordAsync(new AuditEvent(AuditAction.SignInFailed, "User", null,
                "مستخدم غير موجود", request.UserName.Trim(), null), ct);
            return AuthResult.Fail(AuthFailure.InvalidCredentials);
        }

        var now = DateTime.UtcNow;

        if (!user.IsActive)
        {
            await audit.RecordAsync(new AuditEvent(AuditAction.SignInFailed, "User", user.Id,
                "حساب معطّل", user.UserName, user.Id, user.CompanyId), ct);
            return AuthResult.Fail(AuthFailure.Inactive);
        }

        if (user.LockoutEndUtc is { } lockedUntil && lockedUntil > now)
            return AuthResult.Fail(AuthFailure.LockedOut);

        if (!hasher.Verify(user.PasswordHash, request.Password))
        {
            user.FailedAccessCount++;
            if (user.FailedAccessCount >= MaxFailedAccess)
            {
                user.LockoutEndUtc = now + LockoutDuration;
                user.FailedAccessCount = 0;
                await db.SaveChangesAsync(ct);
                return AuthResult.Fail(AuthFailure.LockedOut);
            }

            await db.SaveChangesAsync(ct);
            await audit.RecordAsync(new AuditEvent(AuditAction.SignInFailed, "User", user.Id,
                $"كلمة مرور خاطئة (محاولة {user.FailedAccessCount})", user.UserName, user.Id, user.CompanyId), ct);
            return AuthResult.Fail(AuthFailure.InvalidCredentials);
        }

        if (hasher.NeedsRehash(user.PasswordHash))
            user.PasswordHash = hasher.Hash(request.Password);

        user.FailedAccessCount = 0;
        user.LockoutEndUtc = null;
        user.LastSignInUtc = now;
        await db.SaveChangesAsync(ct);

        var permissions = user.Role?.Permissions ?? Permission.None;
        session.SignIn(user, permissions);
        await audit.RecordAsync(new AuditEvent(AuditAction.SignedIn, "User", user.Id, "", user.UserName, user.Id, user.CompanyId), ct);
        return AuthResult.Ok(user, permissions);
    }

    public async Task<AuthResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default)
    {
        var user = await db.Users.Include(u => u.Role).SingleOrDefaultAsync(u => u.Id == request.UserId, ct)
                   ?? throw new BunyanException(BunyanError.NotFound, "المستخدم غير موجود.");

        if (!hasher.Verify(user.PasswordHash, request.CurrentPassword))
            throw new BunyanException(BunyanError.InvalidCredentials, "كلمة المرور الحالية غير صحيحة.");

        var problems = PasswordPolicy.Check(request.NewPassword, user.UserName);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.WeakPassword, string.Join(" ", problems));

        user.PasswordHash = hasher.Hash(request.NewPassword);
        user.SecurityStamp = Guid.CreateVersion7();
        user.MustChangePassword = false;
        await db.SaveChangesAsync(ct);

        var permissions = user.Role?.Permissions ?? Permission.None;
        session.SignIn(user, permissions);
        await audit.RecordAsync(new AuditEvent(AuditAction.PasswordChanged, "User", user.Id, "", user.UserName, user.Id, user.CompanyId), ct);
        return AuthResult.Ok(user, permissions);
    }

    public async Task SignOutAsync(CancellationToken ct = default)
    {
        if (session.IsAuthenticated)
            await audit.RecordAsync(new AuditEvent(AuditAction.SignedOut, "User", session.UserId, ""), ct);

        session.SignOut();
    }
}
