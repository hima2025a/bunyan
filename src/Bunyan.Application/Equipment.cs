using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record EquipmentView(Guid Id, string Code, string Name, bool IsRented, long HourlyRate, bool IsActive);

public sealed record CreateEquipmentRequest(string Code, string Name, bool IsRented, long HourlyRate);

public sealed record EquipmentUsageView(
    Guid Id, Guid EquipmentId, string EquipmentName, Guid ProjectId, string ProjectCode,
    DateOnly UsageDate, decimal Hours, long HourlyRate, long Amount, Guid DocumentId);

public sealed record CreateEquipmentUsageRequest(
    Guid EquipmentId, Guid ProjectId, DateOnly UsageDate, decimal Hours, string? Notes);

public sealed record EquipmentProjectTotal(Guid ProjectId, string ProjectCode, long Total, decimal Hours);

/// <summary>المعدات والآليات: تسجيل تشغيل على المشروع بقيد، وإجماليات لكل مشروع.</summary>
public interface IEquipmentService
{
    Task<IReadOnlyList<EquipmentView>> ListAsync(CancellationToken ct = default);
    Task<EquipmentView> CreateAsync(CreateEquipmentRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<EquipmentUsageView>> UsageAsync(Guid? projectId = null, CancellationToken ct = default);
    Task<EquipmentUsageView> RecordUsageAsync(CreateEquipmentUsageRequest request, Guid operationId, CancellationToken ct = default);
    Task<IReadOnlyList<EquipmentProjectTotal>> TotalsAsync(CancellationToken ct = default);
}
