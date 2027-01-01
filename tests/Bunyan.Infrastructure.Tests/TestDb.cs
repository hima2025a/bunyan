using Bunyan.Application;
using Bunyan.Domain;
using Bunyan.Infrastructure;
using Bunyan.Migrations.Postgres;
using Bunyan.Migrations.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Bunyan.Infrastructure.Tests;

/// <summary>قاعدة جديدة لكل اختبار. المزود يحدده BUNYAN_TEST_PROVIDER.</summary>
public sealed class TestDb : IAsyncDisposable
{
    public static bool UsePostgres => Environment.GetEnvironmentVariable("BUNYAN_TEST_PROVIDER") == "postgres";

    private DbContextOptions<BunyanDbContext> _options = null!;
    public string SqlitePath { get; } = Path.Combine(Path.GetTempPath(), $"bunyan-{Guid.NewGuid():N}.db");

    public Guid CompanyA { get; private set; }
    public Guid CompanyB { get; private set; }
    public Guid CashA { get; private set; }
    public Guid RevenueA { get; private set; }
    public Guid ProjectB { get; private set; }
    public Guid AdministratorId { get; private set; }
    public Guid AdministratorRoleId { get; private set; }
    public const string AdministratorPassword = "Test-Admin-2027";

    public static UserSession SessionFor(Guid userId, Guid companyId, Permission permissions, string name = "مستخدم")
    {
        var session = new UserSession();
        session.SignIn(new AppUser { Id = userId, CompanyId = companyId, DisplayName = name }, permissions);
        return session;
    }

    /// <summary>جلسة مستخدم إداري كامل الصلاحيات، تُستخدم في اختبارات الترحيل والإلغاء.</summary>
    public UserSession Session { get; private set; } = new();

    public BunyanDbContext NewContext() => new(_options);

    /// <summary>نفس ملف SQLite لكن بدون تفعيل المفاتيح الأجنبية، لإثبات أن الـTriggers وحدها تحمي.</summary>
    public BunyanDbContext NewSqliteContextWithoutForeignKeys() =>
        new(new DbContextOptionsBuilder<BunyanDbContext>(_options)
            .UseSqlite($"Data Source={SqlitePath};Pooling=False")
            .Options);

    /// <summary>قاعدة جديدة بلا بيانات أساسية: للتجهيز الأول واختبارات الشركة الواحدة.</summary>
    public static Task<TestDb> CreateBareAsync() => CreateAsync(seed: false);

    public static async Task<TestDb> CreateAsync(params IInterceptor[] interceptors) =>
        await CreateAsync(true, interceptors);

    public static async Task<TestDb> CreateAsync(bool seed, params IInterceptor[] interceptors)
    {
        var t = new TestDb();
        if (UsePostgres)
        {
            var server = Environment.GetEnvironmentVariable("BUNYAN_POSTGRES")!;
            t._options = PostgresDatabase.Options($"{server};Database=t_{Guid.NewGuid():N}");
        }
        else
        {
            // Pooling=False: لا يبقى مقبض مفتوح على ملف القاعدة بعد إغلاق السياق،
            // فلا تفشل النسخ الاحتياطي/الحذف على ويندوز برسالة «database is locked».
            t._options = SqliteDatabase.Options($"Data Source={t.SqlitePath};Foreign Keys=True;Pooling=False");
        }

        if (interceptors.Length > 0)
            t._options = new DbContextOptionsBuilder<BunyanDbContext>(t._options)
                .AddInterceptors(interceptors).Options;

        await using var db = t.NewContext();
        await DatabaseInitializer.InitializeAsync(db);
        if (seed)
            await t.SeedAsync(db);
        return t;
    }

    private async Task SeedAsync(BunyanDbContext db)
    {
        var a = new Company { Name = "A", CountryCode = "EG", CurrencyCode = "EGP" };
        var b = new Company { Name = "B", CountryCode = "KW", CurrencyCode = "KWD" };
        var cash = new Account { CompanyId = a.Id, Code = "1110", Name = "Cash" };
        var revenue = new Account { CompanyId = a.Id, Code = "4100", Name = "Revenue" };
        var projectB = new Project { CompanyId = b.Id, Code = "P1", Name = "B project" };
        db.AddRange(
            new Currency { Code = "EGP", MinorUnits = 2 },
            new Currency { Code = "KWD", MinorUnits = 3 },
            a, b, cash, revenue, projectB,
            new FiscalPeriod { CompanyId = a.Id, Year = 2026, Month = 12, IsClosed = true },
            new FiscalPeriod { CompanyId = a.Id, Year = 2027, Month = 1 },
            new FiscalPeriod { CompanyId = a.Id, Year = 2027, Month = 2 });
        await db.SaveChangesAsync();

        var role = Role.Administrator(a.Id);
        var accountant = Role.Accountant(a.Id);
        var viewer = Role.Viewer(a.Id);
        var administrator = new AppUser
        {
            CompanyId = a.Id,
            UserName = "admin",
            NormalizedUserName = AppUser.Normalize("admin"),
            DisplayName = "مدير الاختبار",
            PasswordHash = new PasswordHasher(iterations: 10_000).Hash(AdministratorPassword),
            SecurityStamp = Guid.CreateVersion7(),
            CreatedAtUtc = DateTime.UtcNow,
            RoleId = role.Id,
        };
        db.AddRange(role, accountant, viewer, administrator);
        await db.SaveChangesAsync();

        (CompanyA, CompanyB, CashA, RevenueA, ProjectB) = (a.Id, b.Id, cash.Id, revenue.Id, projectB.Id);
        (AdministratorId, AdministratorRoleId) = (administrator.Id, role.Id);

        Session = new UserSession();
        Session.SignIn(administrator, role.Permissions);
    }

    public PostingRequest Request(long amount = 10_000, Guid? operationId = null, Guid? projectId = null,
        Guid? creditAccount = null) => new(
        CompanyA, "REC", new DateOnly(2027, 1, 5),
        operationId ?? Guid.CreateVersion7(), projectId,
        [
            new JournalLine { AccountId = CashA, Debit = amount },
            new JournalLine { AccountId = creditAccount ?? RevenueA, Credit = amount },
        ]);

    public IAuthorizer Authorizer => new Authorizer(Session);

    public IAuditLog Audit(BunyanDbContext db) => new AuditLogService(db, Session, Authorizer);

    /// <summary>مصنع خدمات للاختبارات، حتى لا يتكرر تركيب التبعيات في كل ملف.</summary>
    public static AuthenticationService Auth(BunyanDbContext db, IUserContext session) =>
        new(db, new PasswordHasher(iterations: 10_000), session, new AuditLogService(db, session, new Authorizer(session)));

    public static SetupService Setup(BunyanDbContext db, IUserContext? session = null)
    {
        var actor = session ?? new UserSession();
        return new SetupService(db, new PasswordHasher(iterations: 10_000), new AuditLogService(db, actor, new Authorizer(actor)));
    }

    public static UserManagementService Users(BunyanDbContext db, IUserContext session) =>
        new(db, new Authorizer(session), session, new PasswordHasher(iterations: 10_000),
            new AuditLogService(db, session, new Authorizer(session)));

    public static RoleManagementService Roles(BunyanDbContext db, IUserContext session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)));

    public static CertificateService Certificates(BunyanDbContext db, IUserContext session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    public static ProjectService Projects(BunyanDbContext db, IUserContext session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)));

    public async Task<Document> PostAsync(PostingRequest request)
    {
        await using var db = NewContext();
        return await new PostingService(db, Authorizer, Session, Audit(db)).PostAsync(request);
    }

    /// <summary>خدمة ترحيل بجلسة مختلفة، لاختبار رفض الصلاحيات.</summary>
    public async Task<Document> PostAsAsync(IUserContext user, PostingRequest request)
    {
        await using var db = NewContext();
        return await new PostingService(db, new Authorizer(user), user,
            new AuditLogService(db, user, new Authorizer(user))).PostAsync(request);
    }

    public async Task<Document> CancelAsync(Guid documentId, DateOnly? date = null,
        string reason = "خطأ إدخال", Guid? company = null)
    {
        await using var db = NewContext();
        return await new CancellationService(db, Authorizer, Session, Audit(db)).CancelAsync(new CancellationRequest(
            company ?? CompanyA, documentId, date ?? new DateOnly(2027, 2, 1), reason));
    }

    /// <summary>إلغاء بجلسة مختلفة، لاختبار رفض الصلاحيات.</summary>
    public async Task<Document> CancelAsAsync(IUserContext user, Guid documentId)
    {
        await using var db = NewContext();
        return await new CancellationService(db, new Authorizer(user), user,
            new AuditLogService(db, user, new Authorizer(user))).CancelAsync(
            new CancellationRequest(CompanyA, documentId, new DateOnly(2027, 2, 1), "سبب"));
    }

    public async ValueTask DisposeAsync()
    {
        if (UsePostgres)
        {
            await using var db = NewContext();
            await db.Database.EnsureDeletedAsync();
            return;
        }

        SqliteConnection.ClearAllPools();
        File.Delete(SqlitePath);
    }
}
