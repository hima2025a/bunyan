using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record UserSummary(
    Guid Id,
    string UserName,
    string DisplayName,
    string RoleName,
    Permission Permissions,
    bool IsActive,
    bool IsLocked,
    DateTime? LastSignInUtc);

public sealed record CreateUserRequest(string UserName, string DisplayName, string Password, Guid RoleId);

public sealed record ResetPasswordRequest(Guid UserId, string NewPassword);

/// <summary>
/// إدارة المستخدمين. كل عملية تتطلب صلاحية ManageUsers، وتعمل داخل شركة المستخدم الحالي فقط،
/// ولا تسمح بإزالة آخر مدير نظام نشط.
/// </summary>
public interface IUserManagementService
{
    Task<IReadOnlyList<UserSummary>> ListAsync(CancellationToken ct = default);
    Task<IReadOnlyList<RoleSummary>> ListRolesAsync(CancellationToken ct = default);
    Task<UserSummary> CreateAsync(CreateUserRequest request, CancellationToken ct = default);
    Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default);
    Task SetActiveAsync(Guid userId, bool isActive, CancellationToken ct = default);
    Task ChangeRoleAsync(Guid userId, Guid roleId, CancellationToken ct = default);
}

public sealed record RoleSummary(Guid Id, string Name, Permission Permissions, bool IsSystem);
