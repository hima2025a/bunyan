using Bunyan.Domain;

namespace Bunyan.Application;

public enum AuthFailure
{
    InvalidCredentials,
    LockedOut,
    Inactive,
    SetupRequired,
}

public sealed record AuthResult(
    bool Success,
    Guid? UserId,
    Guid? CompanyId,
    string DisplayName,
    Permission Permissions,
    AuthFailure? Failure,
    Guid SecurityStamp = default)
{
    public static AuthResult Ok(AppUser user, Permission permissions) =>
        new(true, user.Id, user.CompanyId, user.DisplayName, permissions, null, user.SecurityStamp);

    public static AuthResult Fail(AuthFailure failure) =>
        new(false, null, null, "", Permission.None, failure);
}

public sealed record SignInRequest(string UserName, string Password);

public sealed record ChangePasswordRequest(Guid UserId, string CurrentPassword, string NewPassword);

/// <summary>تجزئة كلمة المرور والتحقق منها. التنفيذ في طبقة Infrastructure.</summary>
public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string hash, string password);
    bool NeedsRehash(string hash);
}

/// <summary>هوية المستخدم الحالي داخل التطبيق. تُستخدم لفرض الصلاحيات وربط العمليات بالمستخدم.</summary>
public interface IUserContext
{
    bool IsAuthenticated { get; }
    Guid? UserId { get; }
    Guid? CompanyId { get; }
    string DisplayName { get; }
    Permission Permissions { get; }
    bool Has(Permission permission);
    void SignIn(AppUser user, Permission permissions);
    void SignOut();
}

public interface IAuthenticationService
{
    Task<AuthResult> SignInAsync(SignInRequest request, CancellationToken ct = default);
    Task<AuthResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default);
    Task SignOutAsync(CancellationToken ct = default);
}

/// <summary>حالة التجهيز الأول كما تُعرض للمعالج.</summary>
public sealed record SetupState(
    bool IsComplete,
    bool CompanyReady,
    bool MasterDataReady,
    bool AdministratorReady,
    string? CompanyName,
    DateTime? CompletedAtUtc);

public sealed record SetupRequest(
    string CompanyName,
    string CountryCode,
    string CurrencyCode,
    string AdministratorUserName,
    string AdministratorDisplayName,
    string Password,
    string ConfirmPassword);

public sealed record SetupResult(Guid CompanyId, Guid AdministratorId, bool ResumedFromPartialState);

public interface ISetupService
{
    Task<SetupState> GetStateAsync(CancellationToken ct = default);
    Task<SetupResult> CompleteAsync(SetupRequest request, CancellationToken ct = default);
}

/// <summary>يفرض الصلاحيات في طبقة Application قبل أي عملية.</summary>
public interface IAuthorizer
{
    void Ensure(Permission permission);
}

/// <summary>جلسة قائمة بعد التحقق من القاعدة: الصلاحيات الحالية للدور، والاسم المعروض.</summary>
public sealed record SessionCheck(
    Guid UserId, Guid CompanyId, Permission Permissions, string DisplayName, bool MustChangePassword = false);

/// <summary>
/// يتحقق من جلسة قائمة أمام القاعدة في كل طلب: المستخدم ما زال نشطًا، وبصمة الأمان لم تتغيّر،
/// والصلاحيات تُقرأ من دوره الحالي. تعطيل مستخدم أو تغيير كلمة مروره أو دوره يُبطل جلساته القائمة،
/// ولا تُستخدم صلاحية قديمة محفوظة في الكوكي.
/// </summary>
public interface ISessionValidator
{
    Task<SessionCheck?> ValidateAsync(Guid userId, Guid companyId, Guid securityStamp, CancellationToken ct = default);

    /// <summary>يُنهي كل جلسات المستخدم على كل الأجهزة: بصمة أمان جديدة تُبطل كل كوكي قائمة.</summary>
    Task RevokeAllAsync(Guid userId, CancellationToken ct = default);
}
