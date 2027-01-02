using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// إدارة الأدوار والصلاحيات. أدوار النظام ثابتة (لا تُعدّل ولا تُحذف)، والأدوار المخصّصة
/// يمكن تعديلها وحذفها بشرط ألا يكون هناك مستخدم عليها.
/// </summary>
public sealed class RoleManagementService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit) : IRoleManagementService
{
    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<RoleSummary>> ListAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageUsers);

        return await db.Roles.AsNoTracking()
            .Where(r => r.CompanyId == CompanyId)
            .OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name)
            .Select(r => new RoleSummary(r.Id, r.Name, r.Permissions, r.IsSystem))
            .ToListAsync(ct);
    }

    public async Task<RoleSummary> CreateAsync(CreateRoleRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageUsers);

        var name = (request.Name ?? "").Trim();
        if (name.Length < 2)
            throw new BunyanException(BunyanError.InvalidRequest, "اسم الدور مطلوب (حرفان على الأقل).");
        if (request.Permissions == Permission.None)
            throw new BunyanException(BunyanError.InvalidRequest, "اختر صلاحية واحدة على الأقل.");
        if (await db.Roles.AnyAsync(r => r.CompanyId == CompanyId && r.Name == name, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "يوجد دور بنفس الاسم.");

        var role = new Role { CompanyId = CompanyId, Name = name, Permissions = request.Permissions };
        db.Roles.Add(role);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.RoleCreated, "Role", role.Id,
            $"{role.Name}: {role.Permissions}"), ct);

        return new RoleSummary(role.Id, role.Name, role.Permissions, role.IsSystem);
    }

    public async Task UpdatePermissionsAsync(Guid roleId, Permission permissions, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageUsers);

        var role = await FindAsync(roleId, ct);
        if (role.IsSystem)
            throw new BunyanException(BunyanError.InvalidRequest, "أدوار النظام لا تُعدّل.");
        if (permissions == Permission.None)
            throw new BunyanException(BunyanError.InvalidRequest, "اختر صلاحية واحدة على الأقل.");

        var previous = role.Permissions;
        role.Permissions = permissions;

        // صلاحيات الدور تغيّرت: بصمة أمان جديدة لكل أصحابه، فلا تبقى جلسة قائمة بصلاحية قديمة.
        var members = await db.Users.Where(u => u.CompanyId == CompanyId && u.RoleId == role.Id).ToListAsync(ct);
        foreach (var member in members)
            member.SecurityStamp = Guid.CreateVersion7();

        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.RoleUpdated, "Role", role.Id,
            $"{role.Name}: {previous} -> {permissions}"), ct);
    }

    public async Task DeleteAsync(Guid roleId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageUsers);

        var role = await FindAsync(roleId, ct);
        if (role.IsSystem)
            throw new BunyanException(BunyanError.InvalidRequest, "أدوار النظام لا تُحذف.");
        if (await db.Users.AnyAsync(u => u.CompanyId == CompanyId && u.RoleId == roleId, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "الدور مستخدم من مستخدمين، لا يمكن حذفه.");

        db.Roles.Remove(role);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.RoleDeleted, "Role", roleId, role.Name), ct);
    }

    private async Task<Role> FindAsync(Guid roleId, CancellationToken ct) =>
        await db.Roles.SingleOrDefaultAsync(r => r.CompanyId == CompanyId && r.Id == roleId, ct)
        ?? throw new BunyanException(BunyanError.NotFound, "الدور غير موجود.");
}
