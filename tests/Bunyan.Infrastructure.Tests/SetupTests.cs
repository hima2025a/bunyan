using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>التجهيز الأول: شركة واحدة، بيانات أساسية، ومدير نظام، وقابلية الاستكمال.</summary>
public sealed class SetupTests
{
    private static SetupRequest Request(string userName = "admin", string password = "Bunyan-Admin-2027") =>
        new("شركة البنيان", "EG", "EGP", userName, "مدير النظام", password, password);

    private static ISetupService Service(BunyanDbContext db) =>
        TestDb.Setup(db);

    [Fact]
    public async Task Fresh_installation_reports_setup_required()
    {
        await using var t = await TestDb.CreateBareAsync();
        await using var db = t.NewContext();

        var state = await Service(db).GetStateAsync();

        Assert.False(state.IsComplete);
        Assert.False(state.CompanyReady);
        Assert.Null(state.CompanyName);
    }

    [Fact]
    public async Task Setup_creates_company_master_data_and_one_administrator()
    {
        await using var t = await TestDb.CreateBareAsync();
        await using (var db = t.NewContext())
        {
            var result = await Service(db).CompleteAsync(Request());

            Assert.NotEqual(Guid.Empty, result.CompanyId);
            Assert.NotEqual(Guid.Empty, result.AdministratorId);
            Assert.False(result.ResumedFromPartialState);
        }

        await using var check = t.NewContext();
        Assert.Equal(1, await check.Companies.CountAsync());
        Assert.Equal(3, await check.Roles.CountAsync());
        // دليل الحسابات الابتدائي: نقدية، بنك، مدينون، محتجز لدى العملاء، دفعات مقدمة للمقاولين،
        // دائنون، دفعات مقدمة من العملاء، محتجز مستحق للمقاولين، إيرادات، مصروفات، تكلفة المشروعات.
        var codes = await check.Accounts.OrderBy(a => a.Code).Select(a => a.Code).ToListAsync();
        Assert.Equal(["1110", "1120", "1140", "1210", "1230", "1240", "2110", "2130", "2140", "4100", "5100", "5110", "5120"], codes);
        Assert.Equal(12, await check.FiscalPeriods.CountAsync(p => p.Year == DateTime.UtcNow.Year));
        Assert.Equal(1, await check.Users.CountAsync());

        var admin = await check.Users.Include(u => u.Role).SingleAsync();
        Assert.Equal(Permission.Administrator, admin.Role!.Permissions);
        Assert.NotEqual("Bunyan-Admin-2027", admin.PasswordHash);
        Assert.True(new PasswordHasher().Verify(admin.PasswordHash, "Bunyan-Admin-2027"));
    }

    [Fact]
    public async Task Setup_cannot_run_twice()
    {
        await using var t = await TestDb.CreateBareAsync();
        await using var db = t.NewContext();
        await Service(db).CompleteAsync(Request());

        var failure = await Assert.ThrowsAsync<BunyanException>(() => Service(db).CompleteAsync(Request("other")));

        Assert.Equal(BunyanError.SetupAlreadyComplete, failure.Error);
        Assert.Equal(1, await db.Companies.CountAsync());
    }

    /// <summary>انقطاع بعد خطوة الشركة: الإعادة تكمل ولا تُكرر شيئًا.</summary>
    [Fact]
    public async Task Setup_resumes_after_an_interruption()
    {
        await using var t = await TestDb.CreateBareAsync();
        Guid companyId;
        await using (var partial = t.NewContext())
        {
            var company = new Company { Name = "شركة ناقصة", CountryCode = "EG", CurrencyCode = "EGP" };
            partial.Currencies.Add(new Currency { Code = "EGP", MinorUnits = 2 });
            partial.Companies.Add(company);
            partial.Installations.Add(new Installation
            {
                StartedAtUtc = DateTime.UtcNow,
                CompanyId = company.Id,
                CompanyReadyAtUtc = DateTime.UtcNow,
            });
            await partial.SaveChangesAsync();
            companyId = company.Id;
        }

        await using (var db = t.NewContext())
        {
            var result = await Service(db).CompleteAsync(Request());

            Assert.True(result.ResumedFromPartialState);
            Assert.Equal(companyId, result.CompanyId);
        }

        await using var check = t.NewContext();
        Assert.Equal(1, await check.Companies.CountAsync());
        Assert.Equal(3, await check.Roles.CountAsync());
        // دليل الحسابات الابتدائي: نقدية، بنك، مدينون، محتجز لدى العملاء، دفعات مقدمة للمقاولين،
        // دائنون، دفعات مقدمة من العملاء، محتجز مستحق للمقاولين، إيرادات، مصروفات، تكلفة المشروعات.
        var codes = await check.Accounts.OrderBy(a => a.Code).Select(a => a.Code).ToListAsync();
        Assert.Equal(["1110", "1120", "1140", "1210", "1230", "1240", "2110", "2130", "2140", "4100", "5100", "5110", "5120"], codes);
        Assert.Equal(1, await check.Users.CountAsync());
        Assert.True((await check.Installations.SingleAsync()).IsComplete);
    }

    /// <summary>قاعدة قادمة من المرحلة صفر فيها شركة واحدة: التجهيز يتبنّاها ولا ينشئ ثانية.</summary>
    [Fact]
    public async Task Setup_adopts_an_existing_single_company()
    {
        await using var t = await TestDb.CreateBareAsync();
        Guid companyId;
        await using (var seed = t.NewContext())
        {
            var company = new Company { Name = "شركة قديمة", CountryCode = "EG", CurrencyCode = "EGP" };
            seed.Currencies.Add(new Currency { Code = "EGP", MinorUnits = 2 });
            seed.Companies.Add(company);
            await seed.SaveChangesAsync();
            companyId = company.Id;
        }

        await using (var db = t.NewContext())
        {
            var result = await Service(db).CompleteAsync(Request());
            Assert.Equal(companyId, result.CompanyId);
        }

        await using var check = t.NewContext();
        Assert.Equal(1, await check.Companies.CountAsync());
        Assert.Equal("شركة قديمة", (await check.Companies.SingleAsync()).Name);
        Assert.Equal(1, await check.Users.CountAsync());
    }

    [Theory]
    [InlineData("short1", BunyanError.WeakPassword)]
    [InlineData("alllettersnorythm", BunyanError.WeakPassword)]
    [InlineData("1234567890123", BunyanError.WeakPassword)]
    public async Task Weak_passwords_are_rejected(string password, BunyanError expected)
    {
        await using var t = await TestDb.CreateBareAsync();
        await using var db = t.NewContext();

        var failure = await Assert.ThrowsAsync<BunyanException>(
            () => Service(db).CompleteAsync(Request(password: password)));

        Assert.Equal(expected, failure.Error);
        Assert.Equal(0, await db.Users.CountAsync());
    }

    [Fact]
    public async Task Mismatched_confirmation_is_rejected()
    {
        await using var t = await TestDb.CreateBareAsync();
        await using var db = t.NewContext();
        var request = Request() with { ConfirmPassword = "Bunyan-Admin-2028" };

        var failure = await Assert.ThrowsAsync<BunyanException>(() => Service(db).CompleteAsync(request));

        Assert.Equal(BunyanError.InvalidRequest, failure.Error);
    }

    /// <summary>بعد التجهيز، قاعدة البيانات نفسها ترفض شركة ثانية.</summary>
    [Fact]
    public async Task Database_rejects_a_second_company_after_setup()
    {
        await using var t = await TestDb.CreateBareAsync();
        await using var db = t.NewContext();
        await Service(db).CompleteAsync(Request());

        db.Companies.Add(new Company { Name = "شركة ثانية", CountryCode = "KW", CurrencyCode = "EGP" });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.Companies.CountAsync());
    }
}
