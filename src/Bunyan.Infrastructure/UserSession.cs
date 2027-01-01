using Bunyan.Application;
using Bunyan.Domain;

namespace Bunyan.Infrastructure;

/// <summary>جلسة المستخدم الحالي في التطبيق المكتبي (مستخدم واحد لكل نافذة).</summary>
public sealed class UserSession : IUserContext
{
    private AppUser? _user;

    public bool IsAuthenticated => _user is not null;
    public Guid? UserId => _user?.Id;
    public Guid? CompanyId => _user?.CompanyId;
    public string DisplayName => _user?.DisplayName ?? "";
    public Permission Permissions { get; private set; } = Permission.None;

    public bool Has(Permission permission) =>
        IsAuthenticated && (permission == Permission.None || (Permissions & permission) == permission);

    public void SignIn(AppUser user, Permission permissions)
    {
        _user = user;
        Permissions = permissions;
    }

    public void SignOut()
    {
        _user = null;
        Permissions = Permission.None;
    }
}
