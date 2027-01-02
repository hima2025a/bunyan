using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

public sealed class UserManagementService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IPasswordHasher hasher, IAuditLog audit)
    : IUserManagementService
{
    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<UserSummary>> ListAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageUsers);

        var users = await db.Users.AsNoTracking().Include(u => u.Role)
            .Where(u => u.CompanyId == CompanyId)
            .OrderBy(u => u.DisplayName)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        return users.Select(u => new UserSummary(
            u.Id, u.UserName, u.DisplayName, u.Role?.Name ?? "",
            u.Role?.Permissions ?? Permission.None,
            u.IsActive, u.LockoutEndUtc is { } until && until > now, u.LastSignInUtc)).ToList();
    }

    public async Task<IReadOnlyList<RoleSummary>> ListRolesAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageUsers);

        return await db.Roles.AsNoTracking()
            .Where(r => r.CompanyId == CompanyId)
            .OrderBy(r => r.Name)
            .Select(r => new RoleSummary(r.Id, r.Name, r.Permissions, r.IsSystem))
            .ToListAsync(ct);
    }

    public async Task<UserSummary> CreateAsync(CreateUserRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageUsers);

        if (string.IsNullOrWhiteSpace(request.UserName))
            throw new BunyanException(BunyanError.InvalidRequest, "اسم المستخدم مطلوب.");

        var problems = PasswordPolicy.Check(request.Password, request.UserName);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.WeakPassword, string.Join(" ", problems));

        var normalized = AppUser.Normalize(request.UserName);
        if (await db.Users.AnyAsync(u => u.CompanyId == CompanyId && u.NormalizedUserName == normalized, ct))
            throw new BunyanException(BunyanError.UserNameTaken, "اسم المستخدم مستخدم بالفعل.");

        var role = await db.Roles.SingleOrDefaultAsync(r => r.CompanyId == CompanyId && r.Id == request.RoleId, ct)
                   ?? throw new BunyanException(BunyanError.NotFound, "الدور غير موجود.");

        var user = new AppUser
        {
            CompanyId = CompanyId,
            UserName = request.UserName.Trim(),
            NormalizedUserName = normalized,
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? request.UserName.Trim() : request.DisplayName.Trim(),
            PasswordHash = hasher.Hash(request.Password),
            SecurityStamp = Guid.CreateVersion7(),
            IsActive = true,
            MustChangePassword = true,
            CreatedAtUtc = DateTime.UtcNow,
            RoleId = role.Id,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.UserCreated, "User", user.Id,
            $"{user.UserName} بدور {role.Name}"), ct);

        return new UserSummary(user.Id, user.UserName, user.DisplayName, role.Name, role.Permissions,
            user.IsActive, false, null);
    }

    public async Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageUsers);

        var user = await FindUserAsync(request.UserId, ct);

        var problems = PasswordPolicy.Check(request.NewPassword, user.UserName);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.WeakPassword, string.Join(" ", problems));

        user.PasswordHash = hasher.Hash(request.NewPassword);
        user.SecurityStamp = Guid.CreateVersion7();
        user.MustChangePassword = true;
        user.FailedAccessCount = 0;
        user.LockoutEndUtc = null;
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.PasswordReset, "User", user.Id, user.UserName), ct);
    }

    public async Task SetActiveAsync(Guid userId, bool isActive, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageUsers);

        var user = await FindUserAsync(userId, ct);
        if (!isActive)
        {
            await EnsureNotLastAdministratorAsync(user, ct);
            user.LockoutEndUtc = null;
            user.FailedAccessCount = 0;
        }

        user.IsActive = isActive;
        // بصمة جديدة: كل جلسة قائمة لهذا المستخدم تنتهي فورًا، فلا يعمل بكوكي قديم بعد التعطيل.
        user.SecurityStamp = Guid.CreateVersion7();
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(
            isActive ? AuditAction.UserActivated : AuditAction.UserDeactivated, "User", user.Id, user.UserName), ct);
    }

    public async Task ChangeRoleAsync(Guid userId, Guid roleId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageUsers);

        var user = await FindUserAsync(userId, ct);
        var role = await db.Roles.SingleOrDefaultAsync(r => r.CompanyId == CompanyId && r.Id == roleId, ct)
                   ?? throw new BunyanException(BunyanError.NotFound, "الدور غير موجود.");

        if (user.RoleId != roleId)
            await EnsureNotLastAdministratorAsync(user, ct);

        user.RoleId = role.Id;
        // الدور تغيّر: الجلسات القائمة تُبطل، فلا تبقى صلاحيات الدور القديم في كوكي قديم.
        user.SecurityStamp = Guid.CreateVersion7();
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.UserRoleChanged, "User", user.Id,
            $"{user.UserName} -> {role.Name}"), ct);
    }

    private async Task<AppUser> FindUserAsync(Guid userId, CancellationToken ct) =>
        await db.Users.Include(u => u.Role)
            .SingleOrDefaultAsync(u => u.CompanyId == CompanyId && u.Id == userId, ct)
        ?? throw new BunyanException(BunyanError.NotFound, "المستخدم غير موجود.");

    /// <summary>لا يجوز تعطيل أو تغيير دور آخر مدير نظام نشط، وإلا يُقفل النظام على نفسه.</summary>
    private async Task EnsureNotLastAdministratorAsync(AppUser user, CancellationToken ct)
    {
        var isAdministrator = user.Role is { } role && (role.Permissions & Permission.Administrator) == Permission.Administrator;
        if (!isAdministrator || !user.IsActive)
            return;

        var activeAdministrators = await db.Users.CountAsync(u =>
            u.CompanyId == CompanyId && u.IsActive && u.Id != user.Id
            && db.Roles.Any(r => r.Id == u.RoleId
                && (r.Permissions & Permission.Administrator) == Permission.Administrator), ct);

        if (activeAdministrators == 0)
            throw new BunyanException(BunyanError.InvalidRequest,
                "لا يمكن تعطيل أو تغيير دور آخر مدير نظام نشط.");
    }
}
