using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record ProjectSummary(
    Guid Id,
    string Code,
    string Name,
    string ClientName,
    string ContractNumber,
    long ContractValue,
    ProjectStatus Status,
    DateOnly? StartDate,
    DateOnly? PlannedEndDate,
    int DocumentCount,
    Guid? CustomerId = null);

public sealed record CreateProjectRequest(
    string Code,
    string Name,
    string ClientName,
    string ContractNumber,
    DateOnly? ContractDate,
    long ContractValue,
    DateOnly? StartDate,
    DateOnly? PlannedEndDate,
    string? Notes,
    Guid? CustomerId = null);

public sealed record UpdateProjectRequest(
    string Name,
    string ClientName,
    string ContractNumber,
    DateOnly? ContractDate,
    long ContractValue,
    DateOnly? StartDate,
    DateOnly? PlannedEndDate,
    string? Notes,
    Guid? CustomerId = null);

/// <summary>إدارة المشروعات. القراءة بصلاحية العرض، والكتابة بصلاحية إدارة البيانات الأساسية.</summary>
public interface IProjectService
{
    Task<IReadOnlyList<ProjectSummary>> ListAsync(CancellationToken ct = default);
    Task<ProjectSummary> CreateAsync(CreateProjectRequest request, CancellationToken ct = default);
    Task<ProjectSummary> UpdateAsync(Guid projectId, UpdateProjectRequest request, CancellationToken ct = default);
    Task SetStatusAsync(Guid projectId, ProjectStatus status, CancellationToken ct = default);
}
