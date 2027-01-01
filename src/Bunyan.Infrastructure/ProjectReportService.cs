using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// تقرير المشروع: الإيراد المعتمد من مستخلصات العميل، والتكلفة المعتمدة من مستخلصات المقاولين والعمالة،
/// والهامش بينهما، مع أرصدة المحتجز والدفعات المقدمة. كل الأرقام من مستخلصات مُرحَّلة فقط.
/// </summary>
public sealed class ProjectReportService(BunyanDbContext db, IAuthorizer authorizer, IUserContext session)
    : IProjectReportService
{
    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

    public async Task<IReadOnlyList<ProjectProfitView>> ProjectProfitAsync(Guid? projectId = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var projectsQuery = db.Projects.AsNoTracking().Where(p => p.CompanyId == CompanyId);
        if (projectId is { } id)
            projectsQuery = projectsQuery.Where(p => p.Id == id);
        var projects = await projectsQuery.OrderBy(p => p.Code).ToListAsync(ct);

        var certificates = await db.Certificates.AsNoTracking()
            .Where(c => c.CompanyId == CompanyId && c.Status == CertificateStatus.Posted)
            .Select(c => new { c.ProjectId, c.Kind, c.GrossValue, c.RetentionValue })
            .ToListAsync(ct);

        var movements = await db.FinanceMovements.AsNoTracking()
            .Where(m => m.CompanyId == CompanyId)
            .Select(m => new { m.ProjectId, m.Type, m.Amount })
            .ToListAsync(ct);

        return projects.Select(project =>
        {
            var mine = certificates.Where(c => c.ProjectId == project.Id).ToList();
            var revenue = mine.Where(c => c.Kind == CertificateKind.Client).Sum(c => c.GrossValue);
            var subcontractor = mine.Where(c => c.Kind == CertificateKind.Subcontractor).Sum(c => c.GrossValue);
            var labour = mine.Where(c => c.Kind == CertificateKind.Labour).Sum(c => c.GrossValue);
            var totalCost = subcontractor + labour;
            var myMovements = movements.Where(m => m.ProjectId == project.Id).ToList();

            return new ProjectProfitView(
                project.Id, project.Code, project.Name, project.Status, project.ContractValue,
                revenue, subcontractor, labour, totalCost, revenue - totalCost,
                mine.Count(c => c.Kind == CertificateKind.Client),
                mine.Where(c => c.Kind == CertificateKind.Client).Sum(c => c.RetentionValue),
                myMovements.Where(m => m.Type == MovementType.ClientAdvanceReceived).Sum(m => m.Amount),
                myMovements.Where(m => m.Type == MovementType.PayeeAdvancePaid).Sum(m => m.Amount));
        }).ToList();
    }
}
