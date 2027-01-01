using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>مستخلص العميل: قلب العمل التجاري — تحرير، اعتماد، ثم ترحيل بقيد متوازن.</summary>
public sealed class CertificateTests
{
    private static UserSession Admin(TestDb t) => TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.Administrator);

    private static async Task<Guid> ProjectAsync(TestDb t, UserSession session)
    {
        await using var db = t.NewContext();
        var project = await TestDb.Projects(db, session).CreateAsync(new CreateProjectRequest(
            "PRJ-CERT", "مشروع المستخلص", "عميل", "C-1", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));
        return project.Id;
    }

    private static CertificateService Service(TestDb t, BunyanDbContext db, UserSession session) =>
        new(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session)),
            new PostingService(db, new Authorizer(session), session, new AuditLogService(db, session, new Authorizer(session))));

    private static CreateCertificateRequest Request(Guid projectId, params CertificateLineInput[] lines) => new(
        projectId, CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 500, 1000, "مستخلص يناير",
        lines.Length > 0
            ? lines
            : [new CertificateLineInput("أعمال خرسانة", "م3", 100, 1_000_00L), new CertificateLineInput("حديد", "طن", 10, 5_000_00L)]);

    [Fact]
    public async Task Creating_a_certificate_computes_totals_and_audits()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);

        var certificate = await Service(t, db, session).CreateAsync(Request(projectId));

        Assert.Equal(150_000_00L, certificate.GrossValue);
        Assert.Equal(7_500_00L, certificate.RetentionValue);   // 5%
        Assert.Equal(15_000_00L, certificate.AdvanceValue);    // 10%
        Assert.Equal(127_500_00L, certificate.NetValue);
        Assert.Equal(CertificateStatus.Draft, certificate.Status);
        Assert.Equal(2, certificate.Lines.Count);
        Assert.Contains(await db.AuditEntries.AsNoTracking().ToListAsync(), e => e.Action == AuditAction.CertificateCreated);
    }

    [Fact]
    public async Task Invalid_and_overlapping_certificates_are_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);
        var service = Service(t, db, session);
        await service.CreateAsync(Request(projectId));

        var overlapping = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(Request(projectId)));
        Assert.Equal(BunyanError.InvalidRequest, overlapping.Error);

        var badPeriod = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(
            new CreateCertificateRequest(projectId, CertificateKind.Client, "", new DateOnly(2027, 3, 31), new DateOnly(2027, 3, 1), 0, 0, null, [])));
        Assert.Equal(BunyanError.InvalidRequest, badPeriod.Error);

        var badPercent = await Assert.ThrowsAsync<BunyanException>(() => service.CreateAsync(
            new CreateCertificateRequest(projectId, CertificateKind.Client, "", new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 30), 8_000, 3_000, null, [])));
        Assert.Equal(BunyanError.InvalidRequest, badPercent.Error);
    }

    [Fact]
    public async Task Only_a_draft_can_be_edited_and_approved_once()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);
        var service = Service(t, db, session);
        var created = await service.CreateAsync(Request(projectId));

        var approved = await service.ApproveAsync(created.Id);
        Assert.Equal(CertificateStatus.Approved, approved.Status);

        var editAfterApproval = await Assert.ThrowsAsync<BunyanException>(() => service.UpdateAsync(created.Id,
            new UpdateCertificateRequest(CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 500, 1000, null, [])));
        Assert.Equal(BunyanError.CertificateNotEditable, editAfterApproval.Error);

        var approveAgain = await Assert.ThrowsAsync<BunyanException>(() => service.ApproveAsync(created.Id));
        Assert.Equal(BunyanError.CertificateNotEditable, approveAgain.Error);
    }

    [Fact]
    public async Task Posting_creates_a_balanced_document_and_audits()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);
        var service = Service(t, db, session);
        var created = await service.CreateAsync(Request(projectId));
        await service.ApproveAsync(created.Id);

        var posted = await service.PostAsync(created.Id, Guid.CreateVersion7());
        Assert.Equal(CertificateStatus.Posted, posted.Status);
        Assert.NotNull(posted.DocumentId);

        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == posted.DocumentId);
        Assert.Equal("CERT", document.DocType);
        Assert.Equal(projectId, document.ProjectId);

        var entry = await db.JournalEntries.AsNoTracking().SingleAsync(e => e.DocumentId == document.Id);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.EntryId == entry.Id).ToListAsync();
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Equal(150_000_00L, lines.Sum(l => l.Credit));
        Assert.Contains(await db.AuditEntries.AsNoTracking().ToListAsync(), e => e.Action == AuditAction.CertificatePosted);
    }

    [Fact]
    public async Task Posting_needs_approval_and_happens_once()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);
        var service = Service(t, db, session);
        var created = await service.CreateAsync(Request(projectId));

        var beforeApproval = await Assert.ThrowsAsync<BunyanException>(
            () => service.PostAsync(created.Id, Guid.CreateVersion7()));
        Assert.Equal(BunyanError.CertificateNotApproved, beforeApproval.Error);

        await service.ApproveAsync(created.Id);
        await service.PostAsync(created.Id, Guid.CreateVersion7());

        var second = await Assert.ThrowsAsync<BunyanException>(
            () => service.PostAsync(created.Id, Guid.CreateVersion7()));
        Assert.Equal(BunyanError.CertificateAlreadyPosted, second.Error);
    }

    [Fact]
    public async Task Permissions_and_company_scope_are_enforced()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var admin = Admin(t);
        var projectId = await ProjectAsync(t, admin);

        var viewer = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ViewAccounting);
        var deniedCreate = await Assert.ThrowsAsync<BunyanException>(
            () => Service(t, db, viewer).CreateAsync(Request(projectId)));
        Assert.Equal(BunyanError.NotAuthorized, deniedCreate.Error);

        var created = await Service(t, db, admin).CreateAsync(Request(projectId));
        await Service(t, db, admin).ApproveAsync(created.Id);

        var noPosting = TestDb.SessionFor(Guid.NewGuid(), t.CompanyA, Permission.ManageMasterData);
        var deniedPost = await Assert.ThrowsAsync<BunyanException>(
            () => Service(t, db, noPosting).PostAsync(created.Id, Guid.CreateVersion7()));
        Assert.Equal(BunyanError.NotAuthorized, deniedPost.Error);

        var otherCompany = TestDb.SessionFor(t.AdministratorId, t.CompanyB, Permission.Administrator);
        var hidden = await Assert.ThrowsAsync<BunyanException>(() => Service(t, db, otherCompany).GetAsync(created.Id));
        Assert.Equal(BunyanError.NotFound, hidden.Error);
    }

    [Fact]
    public async Task Posting_into_a_closed_period_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var session = Admin(t);
        var projectId = await ProjectAsync(t, session);
        var service = Service(t, db, session);

        var created = await service.CreateAsync(new CreateCertificateRequest(
            projectId, CertificateKind.Client, "", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), 0, 0, null,
            [new CertificateLineInput("أعمال", "م3", 1, 1_000_00L)]));
        await service.ApproveAsync(created.Id);

        var refused = await Assert.ThrowsAsync<BunyanException>(
            () => service.PostAsync(created.Id, Guid.CreateVersion7()));
        Assert.Equal(BunyanError.PeriodNotOpen, refused.Error);
    }
}
