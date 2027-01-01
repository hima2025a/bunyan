using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record AccountView(Guid Id, string Code, string Name, bool IsPostable);

public sealed record SaveAccountRequest(string Code, string Name, bool IsPostable = true);

/// <summary>
/// دليل الحسابات: القراءة بصلاحية العرض، والإضافة والتعديل بصلاحية إدارة البيانات الأساسية.
/// لا يوجد حذف: الحساب الذي رُحّل عليه يبقى، ويمكن إيقاف الترحيل عليه بدل حذفه.
/// </summary>
public interface IAccountService
{
    Task<IReadOnlyList<AccountView>> ListAsync(CancellationToken ct = default);
    Task<AccountView> CreateAsync(SaveAccountRequest request, CancellationToken ct = default);
    Task<AccountView> UpdateAsync(Guid accountId, SaveAccountRequest request, CancellationToken ct = default);
}
