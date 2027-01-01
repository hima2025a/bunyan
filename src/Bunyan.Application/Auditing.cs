using Bunyan.Domain;

namespace Bunyan.Application;

/// <summary>حدث يُكتب في سجل التدقيق. إن لم يُحدَّد الفاعل يُؤخذ من الجلسة الحالية.</summary>
public sealed record AuditEvent(
    AuditAction Action,
    string EntityType,
    Guid? EntityId,
    string Details,
    string? ActorUserName = null,
    Guid? ActorUserId = null,
    Guid? CompanyId = null);

public sealed record AuditQuery(
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    AuditAction? Action = null,
    string? UserName = null,
    int Take = 200);

public sealed record AuditEntryView(
    Guid Id,
    DateTime OccurredAtUtc,
    string UserName,
    AuditAction Action,
    string EntityType,
    Guid? EntityId,
    string Details);

public interface IAuditLog
{
    /// <summary>يضيف الحدث إلى نفس معاملة العملية ويحفظه فورًا.</summary>
    Task RecordAsync(AuditEvent auditEvent, CancellationToken ct = default);

    /// <summary>قراءة السجل؛ تتطلب صلاحية ViewAuditLog.</summary>
    Task<IReadOnlyList<AuditEntryView>> QueryAsync(AuditQuery query, CancellationToken ct = default);
}

public sealed record CreateRoleRequest(string Name, Permission Permissions);

public interface IRoleManagementService
{
    Task<IReadOnlyList<RoleSummary>> ListAsync(CancellationToken ct = default);
    Task<RoleSummary> CreateAsync(CreateRoleRequest request, CancellationToken ct = default);
    Task UpdatePermissionsAsync(Guid roleId, Permission permissions, CancellationToken ct = default);
    Task DeleteAsync(Guid roleId, CancellationToken ct = default);
}
