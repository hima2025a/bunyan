using Bunyan.Domain;

namespace Bunyan.Application;

/// <summary>صورة ربحية مشروع: ما اعتمدناه للعميل، وما التزمنا به للمقاولين والعمالة، والهامش.</summary>
public sealed record ProjectProfitView(
    Guid ProjectId,
    string ProjectCode,
    string ProjectName,
    ProjectStatus Status,
    long ContractValue,
    long CertifiedRevenue,
    long SubcontractorCost,
    long LabourCost,
    long TotalCost,
    long GrossMargin,
    int CertifiedCount,
    long RetentionHeldByClient,
    long AdvancesReceivedFromClient,
    long AdvancesPaidToPayees);

/// <summary>تقرير المشروع مقابل المستخلص. القراءة تتطلب صلاحية عرض الحسابات.</summary>
public interface IProjectReportService
{
    Task<IReadOnlyList<ProjectProfitView>> ProjectProfitAsync(Guid? projectId = null, CancellationToken ct = default);
}
