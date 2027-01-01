using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

public sealed class ProjectService(
    BunyanDbContext db, IAuthorizer authorizer, IUserContext session, IAuditLog audit) : IProjectService
{
    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<ProjectSummary>> ListAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var projects = await db.Projects.AsNoTracking()
            .Where(p => p.CompanyId == CompanyId)
            .OrderBy(p => p.Code)
            .ToListAsync(ct);

        var counts = await db.Documents.AsNoTracking()
            .Where(d => d.CompanyId == CompanyId && d.ProjectId != null)
            .GroupBy(d => d.ProjectId!.Value)
            .Select(g => new { ProjectId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ProjectId, x => x.Count, ct);

        return projects.Select(p => ToSummary(p, counts.GetValueOrDefault(p.Id))).ToList();
    }

    public async Task<ProjectSummary> CreateAsync(CreateProjectRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);

        var problems = ProjectRules.Check(request.Code, request.Name, request.ContractValue,
            request.StartDate, request.PlannedEndDate);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        var code = request.Code.Trim();
        if (await db.Projects.AnyAsync(p => p.CompanyId == CompanyId && p.Code == code, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "يوجد مشروع بنفس الكود.");

        await EnsureCustomerAsync(request.CustomerId, ct);

        var project = new Project
        {
            CompanyId = CompanyId,
            Code = code,
            Name = request.Name.Trim(),
            ClientName = (request.ClientName ?? "").Trim(),
            ContractNumber = (request.ContractNumber ?? "").Trim(),
            ContractDate = request.ContractDate,
            ContractValue = request.ContractValue,
            StartDate = request.StartDate,
            PlannedEndDate = request.PlannedEndDate,
            Status = ProjectStatus.Planned,
            Notes = request.Notes,
            CustomerId = request.CustomerId,
        };

        db.Projects.Add(project);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.ProjectCreated, "Project", project.Id,
            $"{project.Code} — {project.Name} بقيمة {project.ContractValue}"), ct);

        return ToSummary(project, 0);
    }

    public async Task<ProjectSummary> UpdateAsync(Guid projectId, UpdateProjectRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);

        var project = await FindAsync(projectId, ct);
        if (project.Status == ProjectStatus.Closed)
            throw new BunyanException(BunyanError.ProjectClosed, "المشروع مغلق، لا يُعدّل.");

        var problems = ProjectRules.Check(project.Code, request.Name, request.ContractValue,
            request.StartDate, request.PlannedEndDate);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        await EnsureCustomerAsync(request.CustomerId, ct);

        project.Name = request.Name.Trim();
        project.ClientName = (request.ClientName ?? "").Trim();
        project.ContractNumber = (request.ContractNumber ?? "").Trim();
        project.ContractDate = request.ContractDate;
        project.ContractValue = request.ContractValue;
        project.StartDate = request.StartDate;
        project.PlannedEndDate = request.PlannedEndDate;
        project.Notes = request.Notes;
        project.CustomerId = request.CustomerId;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.ProjectUpdated, "Project", project.Id,
            $"{project.Code} — {project.Name} بقيمة {project.ContractValue}"), ct);

        var documents = await db.Documents.CountAsync(d => d.CompanyId == CompanyId && d.ProjectId == project.Id, ct);
        return ToSummary(project, documents);
    }

    public async Task SetStatusAsync(Guid projectId, ProjectStatus status, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);

        var project = await FindAsync(projectId, ct);
        if (!ProjectRules.CanMove(project.Status, status))
            throw new BunyanException(BunyanError.ProjectClosed,
                $"لا يمكن الانتقال من «{project.Status}» إلى «{status}».");

        var previous = project.Status;
        project.Status = status;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.ProjectStatusChanged, "Project", project.Id,
            $"{project.Code}: {previous} -> {status}"), ct);
    }

    private async Task<Project> FindAsync(Guid projectId, CancellationToken ct) =>
        await db.Projects.SingleOrDefaultAsync(p => p.CompanyId == CompanyId && p.Id == projectId, ct)
        ?? throw new BunyanException(BunyanError.NotFound, "المشروع غير موجود.");

    /// <summary>العميل المختار يجب أن يكون موجودًا في نفس الشركة ونوعه «عميل».</summary>
    private async Task EnsureCustomerAsync(Guid? customerId, CancellationToken ct)
    {
        if (customerId is not { } id)
            return;

        var exists = await db.Parties.AnyAsync(p => p.CompanyId == CompanyId && p.Id == id
                                                    && p.Kind == PartyKind.Customer, ct);
        if (!exists)
            throw new BunyanException(BunyanError.InvalidRequest, "العميل المختار غير موجود في دليل العملاء.");
    }

    private static ProjectSummary ToSummary(Project p, int documents) => new(
        p.Id, p.Code, p.Name, p.ClientName, p.ContractNumber, p.ContractValue, p.Status,
        p.StartDate, p.PlannedEndDate, documents, p.CustomerId);
}
