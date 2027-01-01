namespace Bunyan.Application;

public sealed record CompanyProfile(string Name, string CountryCode, string CurrencyCode);

/// <summary>بيانات الشركة للعرض والطباعة.</summary>
public interface ICompanyProfileService
{
    Task<CompanyProfile> GetAsync(CancellationToken ct = default);
}
