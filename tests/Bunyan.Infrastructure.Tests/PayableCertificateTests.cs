using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// مستخلص المقاول الفرعي والعمالة: تكلفة على المشروع، ومستحق للمقاول، ومحتجز نحتفظ به،
/// واسترداد دفعة مقدمة دفعناها. القيد معكوس الاتجاه عن مستخلص العميل لكنه متوازن بنفس المنطق.
/// </summary>
public sealed class PayableCertificateTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static async Task<Guid> ProjectAsync(TestDb t, UserSession session)
    {
        await using var db = t.NewContext();
        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-SUB", "مشروع المقاول", "عميل", "C-2", new DateOnly(2027, 1, 1), 9_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));
        return project.Id;
    }

    private static CertificateService Service(BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    private static CreateCertificateRequest Subcontractor(Guid projectId, CertificateKind kind = CertificateKind.Subcontractor) => new(
        projectId, kind, "مقاول النجارة", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 1000, 500, null,
        [new CertificateLineInput("أعمال نجارة", "م2", 200, 500_00L)]);

    [Fact]
    public async Task Subcontractor_certificate_posts_cost_payable_retention_and_advance()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);
        var service = Service(db, session);

        var created = await service.CreateAsync(Subcontractor(projectId));
        Assert.Equal(100_000_00L, created.GrossValue);
        Assert.Equal(10_000_00L, created.RetentionValue);   // 10%
        Assert.Equal(5_000_00L, created.AdvanceValue);      // 5%
        Assert.Equal(85_000_00L, created.NetValue);

        await service.ApproveAsync(created.Id);
        var posted = await service.PostAsync(created.Id, Guid.CreateVersion7());
        Assert.Equal(CertificateStatus.Posted, posted.Status);

        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == posted.DocumentId);
        Assert.Equal("SUBCERT", document.DocType);

        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();

        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Equal(100_000_00L, lines.Sum(l => l.Debit));

        var cost = await db.Accounts.AsNoTracking().SingleAsync(a => a.CompanyId == t.CompanyA && a.Code == "5110");
        Assert.Equal(100_000_00L, lines.Single(l => l.AccountId == cost.Id).Debit);
    }

    [Fact]
    public async Task Payee_name_is_required_and_same_period_can_coexist_with_client_certificate()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);
        var service = Service(db, session);

        var missingPayee = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(
            Subcontractor(projectId) with { PayeeName = "  " }));
        Assert.Equal(BunyanError.InvalidRequest, missingPayee.Error);

        var client = await service.CreateAsync(new CreateCertificateRequest(
            projectId, CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 500, 0, null,
            [new CertificateLineInput("أعمال", "م3", 10, 1_000_00L)]));
        var subcontractor = await service.CreateAsync(Subcontractor(projectId));

        Assert.Equal(CertificateKind.Client, client.Kind);
        Assert.Equal(CertificateKind.Subcontractor, subcontractor.Kind);
        Assert.Equal(2, (await service.ListAsync(projectId)).Count);
        Assert.Single(await service.ListAsync(projectId, CertificateKind.Subcontractor));
    }

    [Fact]
    public async Task Labour_certificate_uses_the_same_rules()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);
        var service = Service(db, session);

        var created = await service.CreateAsync(Subcontractor(projectId, CertificateKind.Labour) with { PayeeName = "عمالة يومية" });
        await service.ApproveAsync(created.Id);
        var posted = await service.PostAsync(created.Id, Guid.CreateVersion7());

        Assert.Equal(CertificateKind.Labour, posted.Kind);
        Assert.Equal("عمالة يومية", posted.PayeeName);
        Assert.Equal(85_000_00L, posted.NetValue);
    }
}
