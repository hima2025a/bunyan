using Bunyan.Application;
using Bunyan.Domain;

namespace Bunyan.Infrastructure.Tests;

/// <summary>تقرير المشروع مقابل المستخلص: إيراد معتمد − تكلفة مقاولين وعمالة = الهامش.</summary>
public sealed class ProjectReportTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static CertificateService Certificates(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    [Fact]
    public async Task Profit_report_sums_posted_certificates_only()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);

        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-REP", "مشروع التقرير", "عميل", "C-9", new DateOnly(2027, 1, 1), 10_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = Certificates(db, session);
        var client = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 500, 0, null,
            [new CertificateLineInput("أعمال", "م3", 100, 1_000_00L)]));
        var payee = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Subcontractor, "مقاول النجارة",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
            [new CertificateLineInput("نجارة", "م2", 100, 400_00L)]));
        var draft = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Labour, "عمالة",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
            [new CertificateLineInput("يوميات", "يوم", 10, 200_00L)]));

        await certificates.ApproveAsync(client.Id);
        await certificates.PostAsync(client.Id, Guid.CreateVersion7());
        await certificates.ApproveAsync(payee.Id);
        await certificates.PostAsync(payee.Id, Guid.CreateVersion7());
        // المسودة لا تُحتسب.
        Assert.Equal(CertificateStatus.Draft, draft.Status);

        var report = await new ProjectReportService(db, new Authorizer(session), session).ProjectProfitAsync(project.Id);
        var row = Assert.Single(report);

        Assert.Equal(100_000_00L, row.CertifiedRevenue);
        Assert.Equal(40_000_00L, row.SubcontractorCost);
        Assert.Equal(0, row.LabourCost);
        Assert.Equal(60_000_00L, row.GrossMargin);
        Assert.Equal(5_000_00L, row.RetentionHeldByClient);
        Assert.Equal(1, row.CertifiedCount);
    }

    [Fact]
    public async Task Report_requires_accounting_view_permission()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var denied = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.None);
        var failure = await Assert.ThrowsAsync<BunyanException>(
            () => new ProjectReportService(db, new Authorizer(denied), denied).ProjectProfitAsync());
        Assert.Equal(BunyanError.NotAuthorized, failure.Error);
    }
}
