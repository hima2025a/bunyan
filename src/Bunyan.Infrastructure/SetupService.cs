using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// التجهيز الأول: شركة واحدة + بيانات أساسية + مدير نظام، بخطوات محفوظة كل واحدة على حدة.
/// إعادة التشغيل بعد انقطاع تكمل من آخر خطوة محفوظة، ولا تنشئ نسخة ثانية من أي شيء.
/// </summary>
public sealed class SetupService(BunyanDbContext db, IPasswordHasher hasher, IAuditLog audit) : ISetupService
{
    private static readonly string[] SeedCurrencies = ["EGP", "KWD", "SAR", "AED", "USD"];
    private static readonly (string Code, string Name)[] SeedAccounts =
    [
        ("1110", "نقدية"),
        ("1120", "بنك"),
        ("1140", "مخزون"),
        ("1210", "مدينون"),
        ("1230", "محتجز لدى العملاء"),
        ("1240", "دفعات مقدمة للمقاولين"),
        ("2130", "دفعات مقدمة من العملاء"),
        ("2140", "محتجز مستحق للمقاولين"),
        ("2110", "دائنون"),
        ("4100", "إيرادات"),
        ("5100", "مصروفات"),
        ("5110", "تكلفة المشروعات"),
        ("5120", "مواد ومشتريات"),
    ];

    public async Task<SetupState> GetStateAsync(CancellationToken ct = default)
    {
        var installation = await db.Installations.AsNoTracking()
            .SingleOrDefaultAsync(i => i.Id == Installation.SingletonKey, ct);
        var companyName = await db.Companies.AsNoTracking()
            .OrderBy(c => c.Name).Select(c => c.Name).FirstOrDefaultAsync(ct);

        return new SetupState(
            installation?.IsComplete ?? false,
            installation?.CompanyReadyAtUtc is not null,
            installation?.MasterDataReadyAtUtc is not null,
            installation?.AdministratorReadyAtUtc is not null,
            companyName,
            installation?.CompletedAtUtc);
    }

    public async Task<SetupResult> CompleteAsync(SetupRequest request, CancellationToken ct = default)
    {
        Validate(request);

        var installation = await db.Installations.SingleOrDefaultAsync(i => i.Id == Installation.SingletonKey, ct);
        if (installation?.IsComplete == true)
            throw new BunyanException(BunyanError.SetupAlreadyComplete, "تم تجهيز النظام بالفعل.");

        var resumed = installation is not null
                      && (installation.CompanyReadyAtUtc ?? installation.MasterDataReadyAtUtc) is not null;

        if (installation is null)
        {
            installation = new Installation { StartedAtUtc = DateTime.UtcNow };
            db.Installations.Add(installation);
            await db.SaveChangesAsync(ct);
        }

        var companyId = await EnsureCompanyAsync(installation, request, ct);
        await EnsureMasterDataAsync(installation, companyId, request, ct);
        var administratorId = await EnsureAdministratorAsync(installation, companyId, request, ct);

        installation.CompletedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.SetupCompleted, "Installation", installation.CompanyId,
            $"اكتمل التجهيز الأول للشركة «{request.CompanyName.Trim()}»", request.AdministratorUserName.Trim(),
            administratorId, companyId), ct);

        return new SetupResult(companyId, administratorId, resumed);
    }

    private static void Validate(SetupRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.CompanyName))
            throw new BunyanException(BunyanError.InvalidRequest, "اسم الشركة مطلوب.");
        if (string.IsNullOrWhiteSpace(request.CountryCode) || request.CountryCode.Trim().Length != 2)
            throw new BunyanException(BunyanError.InvalidRequest, "رمز الدولة حرفان.");
        if (string.IsNullOrWhiteSpace(request.CurrencyCode))
            throw new BunyanException(BunyanError.InvalidRequest, "العملة مطلوبة.");
        if (string.IsNullOrWhiteSpace(request.AdministratorUserName))
            throw new BunyanException(BunyanError.InvalidRequest, "اسم مستخدم المدير مطلوب.");
        if (!string.Equals(request.Password, request.ConfirmPassword, StringComparison.Ordinal))
            throw new BunyanException(BunyanError.InvalidRequest, "كلمتا المرور غير متطابقتين.");

        var problems = PasswordPolicy.Check(request.Password, request.AdministratorUserName);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.WeakPassword, string.Join(" ", problems));
    }

    private async Task<Guid> EnsureCompanyAsync(Installation installation, SetupRequest request, CancellationToken ct)
    {
        if (installation.CompanyId is { } existing)
            return existing;

        // قاعدة قادمة من المرحلة صفر قد تحتوي شركة واحدة بلا تجهيز (زرع يدوي أو تجربة).
        // نتبنّاها بدل رفض التجهيز، لأن التنصيب شركة واحدة أصلًا.
        var existingCompanies = await db.Companies.ToListAsync(ct);
        if (existingCompanies.Count > 1)
            throw new BunyanException(BunyanError.SetupAlreadyComplete,
                "توجد أكثر من شركة في هذه القاعدة؛ التنصيب يقبل شركة واحدة.");

        if (existingCompanies.Count == 1)
        {
            var adopted = existingCompanies[0];
            installation.CompanyId = adopted.Id;
            installation.CompanyReadyAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return adopted.Id;
        }

        var currency = request.CurrencyCode.Trim().ToUpperInvariant();
        if (!await db.Currencies.AnyAsync(c => c.Code == currency, ct))
            db.Currencies.Add(new Currency { Code = currency, MinorUnits = currency == "KWD" ? 3 : 2 });

        var company = new Company
        {
            Name = request.CompanyName.Trim(),
            CountryCode = request.CountryCode.Trim().ToUpperInvariant(),
            CurrencyCode = currency,
        };
        db.Companies.Add(company);

        installation.CompanyId = company.Id;
        installation.CompanyReadyAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return company.Id;
    }

    private async Task EnsureMasterDataAsync(
        Installation installation, Guid companyId, SetupRequest request, CancellationToken ct)
    {
        if (installation.MasterDataReadyAtUtc is not null)
            return;

        foreach (var code in SeedCurrencies.Append(request.CurrencyCode.Trim().ToUpperInvariant()).Distinct())
            if (!await db.Currencies.AnyAsync(c => c.Code == code, ct))
                db.Currencies.Add(new Currency { Code = code, MinorUnits = code == "KWD" ? 3 : 2 });

        foreach (var role in new[] { Role.Administrator(companyId), Role.Accountant(companyId), Role.Viewer(companyId) })
            if (!await db.Roles.AnyAsync(r => r.CompanyId == companyId && r.Name == role.Name, ct))
                db.Roles.Add(role);

        foreach (var (code, name) in SeedAccounts)
            if (!await db.Accounts.AnyAsync(a => a.CompanyId == companyId && a.Code == code, ct))
                db.Accounts.Add(new Account { CompanyId = companyId, Code = code, Name = name });

        var year = DateTime.UtcNow.Year;
        for (var month = 1; month <= 12; month++)
            if (!await db.FiscalPeriods.AnyAsync(p => p.CompanyId == companyId && p.Year == year && p.Month == month, ct))
                db.FiscalPeriods.Add(new FiscalPeriod { CompanyId = companyId, Year = year, Month = month });

        installation.MasterDataReadyAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private async Task<Guid> EnsureAdministratorAsync(
        Installation installation, Guid companyId, SetupRequest request, CancellationToken ct)
    {
        var normalized = AppUser.Normalize(request.AdministratorUserName);
        var existing = await db.Users.SingleOrDefaultAsync(
            u => u.CompanyId == companyId && u.NormalizedUserName == normalized, ct);

        if (installation.AdministratorReadyAtUtc is not null && existing is not null)
            return existing.Id;

        var role = await db.Roles.SingleAsync(r => r.CompanyId == companyId && r.IsSystem
                                                   && r.Name == Role.Administrator(companyId).Name, ct);

        var administrator = existing ?? new AppUser
        {
            CompanyId = companyId,
            UserName = request.AdministratorUserName.Trim(),
            NormalizedUserName = normalized,
            CreatedAtUtc = DateTime.UtcNow,
        };

        administrator.DisplayName = string.IsNullOrWhiteSpace(request.AdministratorDisplayName)
            ? request.AdministratorUserName.Trim()
            : request.AdministratorDisplayName.Trim();
        administrator.RoleId = role.Id;
        administrator.PasswordHash = hasher.Hash(request.Password);
        administrator.SecurityStamp = Guid.CreateVersion7();
        administrator.IsActive = true;
        administrator.MustChangePassword = false;
        administrator.FailedAccessCount = 0;
        administrator.LockoutEndUtc = null;

        if (existing is null)
            db.Users.Add(administrator);

        installation.AdministratorReadyAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return administrator.Id;
    }
}
