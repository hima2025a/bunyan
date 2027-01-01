using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>دليل العملاء والمقاولين: كيان واحد بنوعين، كود فريد داخل النوع، وصلاحيات واضحة.</summary>
public sealed class PartyTests
{
    private static PartyService Service(TestDb t, BunyanDbContext db, UserSession? session = null)
    {
        var active = session ?? t.Session;
        return new PartyService(db, active, new Authorizer(active), new AuditLogService(db, active, new Authorizer(active)));
    }

    [Fact]
    public async Task Customer_is_created_and_listed_under_its_kind()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        var customer = await service.CreateAsync(new SavePartyRequest(
            PartyKind.Customer, "C-001", "شركة الإسكان", "01000000000", "100-200-300", "القاهرة"));

        Assert.Equal(PartyKind.Customer, customer.Kind);
        Assert.True(customer.IsActive);
        Assert.Contains(await service.ListAsync(PartyKind.Customer), p => p.Id == customer.Id);
        Assert.DoesNotContain(await service.ListAsync(PartyKind.Subcontractor), p => p.Id == customer.Id);
    }

    [Fact]
    public async Task Same_code_is_allowed_in_the_other_kind_only()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        await service.CreateAsync(new SavePartyRequest(PartyKind.Customer, "100", "عميل", null, null, null));
        await service.CreateAsync(new SavePartyRequest(PartyKind.Subcontractor, "100", "مقاول", null, null, null));

        var duplicate = await Assert.ThrowsAsync<BunyanException>(() =>
            service.CreateAsync(new SavePartyRequest(PartyKind.Customer, "100", "عميل آخر", null, null, null)));
        Assert.Equal(BunyanError.InvalidRequest, duplicate.Error);
    }

    [Fact]
    public async Task Party_is_updated_and_can_be_deactivated()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        var created = await service.CreateAsync(new SavePartyRequest(
            PartyKind.Subcontractor, "S-1", "مقاول نجارة", null, null, null));

        var updated = await service.UpdateAsync(created.Id, new SavePartyRequest(
            PartyKind.Subcontractor, "S-1", "مقاول نجارة وأعمال خشب", "01111111111", null, "الجيزة"));
        Assert.Equal("مقاول نجارة وأعمال خشب", updated.Name);
        Assert.Equal("01111111111", updated.Phone);

        var stopped = await service.SetActiveAsync(created.Id, false);
        Assert.False(stopped.IsActive);
        Assert.False((await db.Parties.SingleAsync(p => p.Id == created.Id)).IsActive);
    }

    [Fact]
    public async Task Empty_code_or_name_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var service = Service(t, db);

        var failure = await Assert.ThrowsAsync<BunyanException>(() =>
            service.CreateAsync(new SavePartyRequest(PartyKind.Customer, "  ", "", null, null, null)));
        Assert.Equal(BunyanError.InvalidRequest, failure.Error);
    }

    [Fact]
    public async Task Viewer_can_read_but_cannot_create()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var viewer = TestDb.SessionFor(t.AdministratorId, t.CompanyA, Permission.ViewAccounting, "مطّلع");
        var service = Service(t, db, viewer);

        Assert.Empty(await service.ListAsync());

        var failure = await Assert.ThrowsAsync<BunyanException>(() =>
            service.CreateAsync(new SavePartyRequest(PartyKind.Customer, "C-9", "عميل", null, null, null)));
        Assert.Equal(BunyanError.NotAuthorized, failure.Error);
    }
}

/// <summary>ربط المشروع بعميل من الدليل: الاسم النصي القديم يبقى كما هو، والربط يُضاف بجانبه.</summary>
public sealed class ProjectCustomerLinkTests
{
    [Fact]
    public async Task Project_links_to_a_customer_and_keeps_the_free_text_name()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var customer = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Customer, "C-100", "شركة الإسكان", null, null, null));

        var projects = new ProjectService(db, t.Authorizer, t.Session, t.Audit(db));
        var project = await projects.CreateAsync(new CreateProjectRequest(
            "PRJ-9", "برج النيل", "اسم قديم مكتوب يدويًا", "CN-9", null, 1_000_000,
            null, null, null, customer.Id));

        Assert.Equal(customer.Id, project.CustomerId);
        Assert.Equal("اسم قديم مكتوب يدويًا", project.ClientName);
    }

    [Fact]
    public async Task Project_without_a_customer_link_keeps_working()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var projects = new ProjectService(db, t.Authorizer, t.Session, t.Audit(db));

        var project = await projects.CreateAsync(new CreateProjectRequest(
            "PRJ-10", "مشروع قديم", "عميل نصي", "CN-10", null, 500_000, null, null, null));

        Assert.Null(project.CustomerId);
        Assert.Equal("عميل نصي", project.ClientName);
    }

    [Fact]
    public async Task Linking_to_a_missing_customer_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var projects = new ProjectService(db, t.Authorizer, t.Session, t.Audit(db));

        var failure = await Assert.ThrowsAsync<BunyanException>(() => projects.CreateAsync(new CreateProjectRequest(
            "PRJ-11", "مشروع", "عميل", "CN-11", null, 500_000, null, null, null, Guid.CreateVersion7())));

        Assert.Equal(BunyanError.InvalidRequest, failure.Error);
    }
}

/// <summary>ربط مستخلص المقاول بدليل المقاولين: الاسم النصي يبقى، والربط يُضاف بجانبه.</summary>
public sealed class CertificatePayeeLinkTests
{
    private static async Task<Guid> ProjectAsync(TestDb t)
    {
        await using var db = t.NewContext();
        var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
            "PRJ-PAYEE", "مشروع الربط", "عميل", "C-2", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));
        return project.Id;
    }

    private static CertificateService Certificates(TestDb t, BunyanDbContext db) =>
        new(db, t.Authorizer, t.Session, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    [Fact]
    public async Task Subcontractor_certificate_links_to_a_party_and_keeps_its_text_name()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var subcontractor = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Subcontractor, "S-7", "مقاول النجارة", null, null, null));

        var projectId = await ProjectAsync(t);
        var certificates = Certificates(t, db);
        var created = await certificates.CreateAsync(new CreateCertificateRequest(
            projectId, CertificateKind.Subcontractor, "اسم قديم مكتوب يدويًا",
            new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 31), 0, 0, null,
            [new CertificateLineInput("أعمال نجارة", "م3", 1, 1_000_00L)], subcontractor.Id));

        Assert.Equal("اسم قديم مكتوب يدويًا", created.PayeeName);
        var stored = await db.Certificates.SingleAsync(c => c.Id == created.Id);
        Assert.Equal(subcontractor.Id, stored.PayeePartyId);
    }

    [Fact]
    public async Task Linking_a_certificate_to_a_customer_party_is_refused()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var parties = new PartyService(db, t.Session, t.Authorizer, t.Audit(db));
        var customer = await parties.CreateAsync(new SavePartyRequest(
            PartyKind.Customer, "C-7", "عميل", null, null, null));

        var projectId = await ProjectAsync(t);
        var failure = await Assert.ThrowsAsync<BunyanException>(() => Certificates(t, db).CreateAsync(
            new CreateCertificateRequest(projectId, CertificateKind.Subcontractor, "مقاول",
                new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 31), 0, 0, null,
                [new CertificateLineInput("أعمال", "م3", 1, 1_000_00L)], customer.Id)));

        Assert.Equal(BunyanError.InvalidRequest, failure.Error);
    }
}

/// <summary>كشف حساب الطرف: يجمع المستندات المرحّلة بالربط أو بالاسم النصي، والرصيد جارٍ.</summary>
public sealed class PartyStatementTests
{
    private static PartyService Parties(TestDb t, BunyanDbContext db) =>
        new(db, t.Session, t.Authorizer, t.Audit(db));

    private static CertificateService Certificates(TestDb t, BunyanDbContext db) =>
        new(db, t.Authorizer, t.Session, t.Audit(db), new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));

    [Fact]
    public async Task Customer_statement_collects_posted_client_certificates_of_linked_projects()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var customer = await Parties(t, db).CreateAsync(new SavePartyRequest(
            PartyKind.Customer, "C-ST", "شركة الإسكان", null, null, null));

        var projects = new ProjectService(db, t.Authorizer, t.Session, t.Audit(db));
        var project = await projects.CreateAsync(new CreateProjectRequest(
            "PRJ-ST", "برج الكشف", "شركة الإسكان", "C-3", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null, customer.Id));

        var certificates = Certificates(t, db);
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Client, "", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
            [new CertificateLineInput("أعمال", "م3", 1, 1_000_00L)]));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        var statement = await Parties(t, db).StatementAsync(customer.Id);

        Assert.Single(statement.Lines);
        Assert.Equal(1_000_00L, statement.Lines[0].Debit);
        Assert.Equal(1_000_00L, statement.ClosingBalance);   // مدين: مستحق على العميل
    }

    [Fact]
    public async Task Subcontractor_statement_has_certificates_credit_and_payments_debit()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();

        var subcontractor = await Parties(t, db).CreateAsync(new SavePartyRequest(
            PartyKind.Subcontractor, "S-ST", "مقاول النجارة", null, null, null));

        var projects = new ProjectService(db, t.Authorizer, t.Session, t.Audit(db));
        var project = await projects.CreateAsync(new CreateProjectRequest(
            "PRJ-SUB", "برج المقاول", "عميل", "C-4", new DateOnly(2027, 1, 1), 5_000_000_00L,
            new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

        var certificates = Certificates(t, db);
        var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
            project.Id, CertificateKind.Subcontractor, "مقاول النجارة",
            new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
            [new CertificateLineInput("نجارة", "م3", 1, 500_00L)], subcontractor.Id));
        await certificates.ApproveAsync(certificate.Id);
        await certificates.PostAsync(certificate.Id, Guid.CreateVersion7());

        var payments = new PaymentService(db, t.Authorizer, t.Session, t.Audit(db),
            new PostingService(db, t.Authorizer, t.Session, t.Audit(db)));
        await payments.CreateAsync(new CreatePaymentRequest(
            "مقاول النجارة", project.Id, new DateOnly(2027, 2, 5), 200_00L, PaymentMethod.Cash, "س-1", null),
            Guid.CreateVersion7());

        var statement = await Parties(t, db).StatementAsync(subcontractor.Id);

        Assert.Equal(2, statement.Lines.Count);
        Assert.Equal(-500_00L, statement.Lines[0].Balance);   // دائن: مستحق للمقاول
        Assert.Equal(-300_00L, statement.ClosingBalance);      // بعد سداد ٢٠٠
    }
}
