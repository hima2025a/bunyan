using Bunyan.Application;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

public sealed class CompanyProfileService(BunyanDbContext db, IUserContext session) : ICompanyProfileService
{
    public async Task<CompanyProfile> GetAsync(CancellationToken ct = default)
    {
        var companyId = session.CompanyId
            ?? throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

        var company = await db.Companies.AsNoTracking().SingleOrDefaultAsync(c => c.Id == companyId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "بيانات الشركة غير موجودة.");

        return new CompanyProfile(company.Name, company.CountryCode, company.CurrencyCode);
    }
}
