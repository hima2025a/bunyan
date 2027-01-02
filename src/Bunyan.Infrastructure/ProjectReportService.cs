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

        // الإيراد والتكلفة من القيود المرحّلة على حسابات ٤ و٥، مجمَّعة بالمشروع.
        // القيد العكسي (إلغاء مستند) يخصم نفسه تلقائيًا، وما لم يُرحَّل لا يظهر.
        var ledger = await (from line in db.JournalLines.AsNoTracking()
                            join account in db.Accounts.AsNoTracking() on line.AccountId equals account.Id
                            where line.CompanyId == CompanyId
                                  && line.ProjectId != null
                                  && (account.Code.StartsWith("4") || account.Code.StartsWith("5"))
                            select new
                            {
                                ProjectId = line.ProjectId!.Value,
                                account.Code,
                                line.Debit,
                                line.Credit,
                            })
            .ToListAsync(ct);

        var certificates = await db.Certificates.AsNoTracking()
            .Where(c => c.CompanyId == CompanyId && c.Status == CertificateStatus.Posted)
            .Select(c => new { c.ProjectId, c.Kind, c.RetentionValue })
            .ToListAsync(ct);

        var movements = await db.FinanceMovements.AsNoTracking()
            .Where(m => m.CompanyId == CompanyId)
            .Select(m => new { m.ProjectId, m.Type, m.Amount })
            .ToListAsync(ct);

        return projects.Select(project =>
        {
            var mine = ledger.Where(l => l.ProjectId == project.Id).ToList();

            long Credit(string code) => mine.Where(l => l.Code == code).Sum(l => l.Credit - l.Debit);
            long Debit(string code) => mine.Where(l => l.Code == code).Sum(l => l.Debit - l.Credit);

            // الإيراد: دائن حسابات ٤ ناقص مدينها (الخصومات والعكس).
            var revenue = mine.Where(l => l.Code.StartsWith("4")).Sum(l => l.Credit - l.Debit);

            var subcontractor = Debit("5110");
            var materials = Debit("5120");
            var labour = Debit("5130");
            // ٥١٥٠ استرداد داخلي لتكلفة المعدة داخل الشركة، لا يخصم من تكلفة المشروع:
            // تشغيل المعدة على المشروع تكلفة عليه كاملة، والاسترداد يعوّض تكلفة الأصل على مستوى الشركة.
            var equipment = Debit("5140");
            var other = mine.Where(l => l.Code.StartsWith("5")
                                        && l.Code is not ("5110" or "5120" or "5130" or "5140" or "5150"))
                .Sum(l => l.Debit - l.Credit);

            var totalCost = subcontractor + materials + labour + equipment + other;

            var projectCertificates = certificates.Where(c => c.ProjectId == project.Id).ToList();
            var myMovements = movements.Where(m => m.ProjectId == project.Id).ToList();

            return new ProjectProfitView(
                project.Id, project.Code, project.Name, project.Status, project.ContractValue,
                revenue, subcontractor, labour, totalCost, revenue - totalCost,
                projectCertificates.Count(c => c.Kind == CertificateKind.Client),
                projectCertificates.Where(c => c.Kind == CertificateKind.Client).Sum(c => c.RetentionValue),
                myMovements.Where(m => m.Type == MovementType.ClientAdvanceReceived).Sum(m => m.Amount),
                myMovements.Where(m => m.Type == MovementType.PayeeAdvancePaid).Sum(m => m.Amount),
                materials, equipment, other);
        }).ToList();
    }
}
