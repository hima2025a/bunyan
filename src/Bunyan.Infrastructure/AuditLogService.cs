using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// سجل تدقيق إضافي فقط: الواجهة لا تعرض إلا الإضافة والقراءة، والقاعدة تمنع التعديل والحذف بالـTriggers.
/// </summary>
public sealed class AuditLogService(BunyanDbContext db, IUserContext session, IAuthorizer authorizer) : IAuditLog
{
    private const int MaxDetailsLength = 1024;

    public async Task RecordAsync(AuditEvent auditEvent, CancellationToken ct = default)
    {
        var details = auditEvent.Details ?? "";
        if (details.Length > MaxDetailsLength)
            details = details[..MaxDetailsLength];

        db.AuditEntries.Add(new AuditEntry
        {
            CompanyId = auditEvent.CompanyId ?? session.CompanyId,
            OccurredAtUtc = DateTime.UtcNow,
            UserId = auditEvent.ActorUserId ?? session.UserId,
            UserName = Truncate(auditEvent.ActorUserName ?? session.DisplayName, 64),
            Action = auditEvent.Action,
            EntityType = Truncate(auditEvent.EntityType, 64),
            EntityId = auditEvent.EntityId,
            Details = details,
        });

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AuditEntryView>> QueryAsync(AuditQuery query, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAuditLog);

        var entries = db.AuditEntries.AsNoTracking();
        if (query.FromUtc is { } from)
            entries = entries.Where(e => e.OccurredAtUtc >= from);
        if (query.ToUtc is { } to)
            entries = entries.Where(e => e.OccurredAtUtc <= to);
        if (query.Action is { } action)
            entries = entries.Where(e => e.Action == action);
        if (!string.IsNullOrWhiteSpace(query.UserName))
        {
            var name = query.UserName.Trim();
            entries = entries.Where(e => EF.Functions.Like(e.UserName, $"%{name}%"));
        }

        var take = Math.Clamp(query.Take, 1, 1000);
        return await entries
            .OrderByDescending(e => e.OccurredAtUtc)
            .Take(take)
            .Select(e => new AuditEntryView(
                e.Id, e.OccurredAtUtc, e.UserName, e.Action, e.EntityType, e.EntityId, e.Details))
            .ToListAsync(ct);
    }

    private static string Truncate(string value, int length) =>
        string.IsNullOrEmpty(value) ? "" : value.Length <= length ? value : value[..length];
}
