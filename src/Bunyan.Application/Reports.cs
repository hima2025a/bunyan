using Bunyan.Domain;

namespace Bunyan.Application;

/// <summary>
/// صورة ربحية مشروع. الإيراد والتكلفة يُقرآن من القيود المرحّلة على حسابات ٤ (إيراد) و٥ (تكلفة)
/// مجمَّعة بالمشروع: ما لم يُقيَّد لا يُحسب، والقيد العكسي يخصم نفسه، فلا تكلفة مرتين.
/// </summary>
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
    long AdvancesPaidToPayees,
    long MaterialsCost = 0,
    long EquipmentCost = 0,
    long OtherCost = 0);

/// <summary>تقرير المشروع مقابل المستخلص. القراءة تتطلب صلاحية عرض الحسابات.</summary>
public interface IProjectReportService
{
    Task<IReadOnlyList<ProjectProfitView>> ProjectProfitAsync(Guid? projectId = null, CancellationToken ct = default);
}
