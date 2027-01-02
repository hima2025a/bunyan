using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Bunyan.Infrastructure;

public sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
    v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
    v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

public sealed class BunyanDbContext(DbContextOptions<BunyanDbContext> options) : DbContext(options)
{
    public DbSet<Currency> Currencies => Set<Currency>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<FiscalPeriod> FiscalPeriods => Set<FiscalPeriod>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Installation> Installations => Set<Installation>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<Certificate> Certificates => Set<Certificate>();
    public DbSet<CertificateLine> CertificateLines => Set<CertificateLine>();
    public DbSet<FinanceMovement> FinanceMovements => Set<FinanceMovement>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<Party> Parties => Set<Party>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<PartyOpening> PartyOpenings => Set<PartyOpening>();
    public DbSet<ApprovalPolicy> ApprovalPolicies => Set<ApprovalPolicy>();
    public DbSet<PurchaseInvoice> PurchaseInvoices => Set<PurchaseInvoice>();
    public DbSet<PurchaseLine> PurchaseLines => Set<PurchaseLine>();
    public DbSet<StoreItem> StoreItems => Set<StoreItem>();
    public DbSet<StoreDocument> StoreDocuments => Set<StoreDocument>();
    public DbSet<StoreLine> StoreLines => Set<StoreLine>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<Equipment> Equipment => Set<Equipment>();
    public DbSet<EquipmentUsage> EquipmentUsage => Set<EquipmentUsage>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<PayrollRun> PayrollRuns => Set<PayrollRun>();
    public DbSet<PayrollLine> PayrollLines => Set<PayrollLine>();
    public DbSet<Cheque> Cheques => Set<Cheque>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
        builder.Properties<DateTime>().HaveConversion<UtcConverter>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Currency>(e => e.HasKey(x => x.Code));

        model.Entity<Company>(e => e.HasOne<Currency>().WithMany().HasForeignKey(x => x.CurrencyCode));

        model.Entity<Project>(e =>
        {
            Tenant(e);
            e.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
            e.Property(x => x.Code).HasMaxLength(32).IsRequired();
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.ClientName).HasMaxLength(128).IsRequired();
            e.Property(x => x.ContractNumber).HasMaxLength(64).IsRequired();
            e.Property(x => x.Notes).HasMaxLength(512);
            e.HasIndex(x => new { x.CompanyId, x.CustomerId });
        });

        model.Entity<Account>(e =>
        {
            Tenant(e);
            e.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
        });

        model.Entity<Document>(e =>
        {
            Tenant(e);
            e.HasOne<Project>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ProjectId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasIndex(x => new { x.CompanyId, x.DocType, x.Year, x.Number }).IsUnique();
            e.HasIndex(x => new { x.CompanyId, x.OperationId }).IsUnique();
            // الهوية مرتبطة بالمستند: لا يمكن ترحيل أو إلغاء باسم مستخدم غير موجود في نفس الشركة.
            e.HasOne<AppUser>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.CreatedByUserId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<AppUser>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.CancelledByUserId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
        });

        model.Entity<Cheque>(e =>
        {
            Tenant(e);
            e.HasOne<Project>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ProjectId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Document>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.RegisterDocumentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Document>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.SettleDocumentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.Property(x => x.PartyName).HasMaxLength(128).IsRequired();
            e.Property(x => x.ChequeNumber).HasMaxLength(64).IsRequired();
            e.Property(x => x.BankName).HasMaxLength(64).IsRequired();
            e.Property(x => x.Notes).HasMaxLength(512);
            e.HasIndex(x => new { x.CompanyId, x.Kind, x.DueDate });
            e.ToTable(t => t.HasCheckConstraint("CK_Cheques_Amount", "\"Amount\" > 0"));
        });

        model.Entity<Employee>(e =>
        {
            Tenant(e);
            e.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
            e.Property(x => x.Code).HasMaxLength(32).IsRequired();
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Job).HasMaxLength(64).IsRequired();
        });

        model.Entity<PayrollRun>(e =>
        {
            Tenant(e);
            e.HasOne<Document>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.DocumentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.Property(x => x.Notes).HasMaxLength(512);
            e.HasIndex(x => new { x.CompanyId, x.Year, x.Month }).IsUnique();
            e.HasMany(x => x.Lines).WithOne()
                .HasForeignKey(x => new { x.CompanyId, x.PayrollRunId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.ToTable(t => t.HasCheckConstraint("CK_PayrollRuns_Month", "\"Month\" BETWEEN 1 AND 12"));
        });

        model.Entity<PayrollLine>(e =>
        {
            Tenant(e);
            e.HasOne<Employee>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.EmployeeId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Project>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ProjectId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasIndex(x => new { x.CompanyId, x.PayrollRunId, x.SortOrder });
        });

        model.Entity<Equipment>(e =>
        {
            Tenant(e);
            e.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
            e.Property(x => x.Code).HasMaxLength(32).IsRequired();
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
        });

        model.Entity<EquipmentUsage>(e =>
        {
            Tenant(e);
            e.HasOne<Equipment>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.EquipmentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Project>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ProjectId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Document>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.DocumentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.Property(x => x.Hours).HasPrecision(18, 2);
            e.Property(x => x.Notes).HasMaxLength(512);
            e.HasIndex(x => new { x.CompanyId, x.ProjectId, x.UsageDate });
            e.ToTable(t => t.HasCheckConstraint("CK_EquipmentUsage_Hours", "\"Hours\" > 0"));
        });

        model.Entity<Expense>(e =>
        {
            Tenant(e);
            e.HasOne<Project>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ProjectId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Document>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.DocumentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.Property(x => x.Description).HasMaxLength(256).IsRequired();
            e.Property(x => x.Reference).HasMaxLength(64);
            e.Property(x => x.Notes).HasMaxLength(512);
            e.HasIndex(x => new { x.CompanyId, x.ExpenseDate });
            e.ToTable(t => t.HasCheckConstraint("CK_Expenses_Amount", "\"Amount\" > 0"));
        });

        model.Entity<Payment>(e =>
        {
            Tenant(e);
            e.HasOne<Project>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ProjectId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Document>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.DocumentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.Property(x => x.PartyName).HasMaxLength(128).IsRequired();
            e.Property(x => x.Reference).HasMaxLength(64);
            e.Property(x => x.Notes).HasMaxLength(512);
            e.HasIndex(x => new { x.CompanyId, x.PartyName, x.PaymentDate });
            e.ToTable(t => t.HasCheckConstraint("CK_Payments_Amount", "\"Amount\" > 0"));
        });

        model.Entity<StoreItem>(e =>
        {
            Tenant(e);
            e.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
            e.Property(x => x.Code).HasMaxLength(32).IsRequired();
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Unit).HasMaxLength(32).IsRequired();
            e.Property(x => x.QuantityOnHand).HasPrecision(18, 3);
        });

        model.Entity<StoreDocument>(e =>
        {
            Tenant(e);
            e.HasOne<Project>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ProjectId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Document>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.DocumentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.Property(x => x.Notes).HasMaxLength(512);
            e.HasIndex(x => new { x.CompanyId, x.Kind, x.DocumentDate });
            e.HasMany(x => x.Lines).WithOne()
                .HasForeignKey(x => new { x.CompanyId, x.StoreDocumentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
        });

        model.Entity<StoreLine>(e =>
        {
            Tenant(e);
            e.HasOne<StoreItem>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ItemId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.Property(x => x.Quantity).HasPrecision(18, 3);
            e.HasIndex(x => new { x.CompanyId, x.StoreDocumentId, x.SortOrder });
        });

        model.Entity<Supplier>(e =>
        {
            Tenant(e);
            e.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
            e.Property(x => x.Code).HasMaxLength(32).IsRequired();
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(32);
            e.Property(x => x.TaxNumber).HasMaxLength(64);
        });

        model.Entity<ApprovalPolicy>(e =>
        {
            Tenant(e);
            e.HasIndex(x => x.CompanyId).IsUnique();
        });

        model.Entity<Attachment>(e =>
        {
            Tenant(e);
            e.HasIndex(x => new { x.CompanyId, x.EntityType, x.EntityId });
            e.Property(x => x.EntityType).HasMaxLength(32).IsRequired();
            e.Property(x => x.FileName).HasMaxLength(256).IsRequired();
            e.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
            e.Property(x => x.StorageKey).HasMaxLength(256).IsRequired();
            e.Property(x => x.Notes).HasMaxLength(512);
            // القيم الفارغة متعددة مسموحة في المزوّدين، فالفهرس يحمي الطلبات المكررة فقط.
            e.HasIndex(x => new { x.CompanyId, x.OperationId }).IsUnique();
        });

        model.Entity<PartyOpening>(e =>
        {
            Tenant(e);
            e.HasIndex(x => x.PartyId);
            // مستند واحد لكل رصيد افتتاحي: إعادة إرسال الطلب لا تكتب سجلين.
            e.HasIndex(x => x.DocumentId).IsUnique();
        });

        model.Entity<PaymentAllocation>(e =>
        {
            Tenant(e);
            e.HasIndex(x => new { x.CompanyId, x.DocumentRefId });
            e.HasIndex(x => new { x.CompanyId, x.PaymentId });
        });

        model.Entity<Party>(e =>
        {
            Tenant(e);
            e.HasIndex(x => new { x.CompanyId, x.Kind, x.Code }).IsUnique();
            e.Property(x => x.Code).HasMaxLength(32).IsRequired();
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(32);
            e.Property(x => x.TaxNumber).HasMaxLength(64);
            e.Property(x => x.Address).HasMaxLength(256);
        });

        model.Entity<PurchaseInvoice>(e =>
        {
            Tenant(e);
            e.HasOne<Supplier>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.SupplierId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Project>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ProjectId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Document>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.DocumentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.Property(x => x.SupplierReference).HasMaxLength(64);
            e.Property(x => x.Notes).HasMaxLength(512);
            e.HasIndex(x => new { x.CompanyId, x.ProjectId, x.InvoiceDate });
            e.HasMany(x => x.Lines).WithOne()
                .HasForeignKey(x => new { x.CompanyId, x.InvoiceId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
        });

        model.Entity<PurchaseLine>(e =>
        {
            Tenant(e);
            e.Property(x => x.Description).HasMaxLength(256).IsRequired();
            e.Property(x => x.Unit).HasMaxLength(32).IsRequired();
            e.Property(x => x.Quantity).HasPrecision(18, 3);
            e.HasIndex(x => new { x.CompanyId, x.InvoiceId, x.SortOrder });
        });

        model.Entity<FinanceMovement>(e =>
        {
            Tenant(e);
            e.HasOne<Project>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ProjectId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Document>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.DocumentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.Property(x => x.PartyName).HasMaxLength(128).IsRequired();
            e.Property(x => x.Notes).HasMaxLength(512);
            e.HasIndex(x => new { x.CompanyId, x.ProjectId, x.MovementDate });
            e.ToTable(t => t.HasCheckConstraint("CK_FinanceMovements_Amount", "\"Amount\" > 0"));
        });

        model.Entity<Certificate>(e =>
        {
            Tenant(e);
            e.HasOne<Project>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ProjectId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasIndex(x => new { x.CompanyId, x.Year, x.Number }).IsUnique();
            e.HasIndex(x => new { x.CompanyId, x.ProjectId, x.PeriodFrom });
            e.Property(x => x.Notes).HasMaxLength(512);
            e.Property(x => x.PayeeName).HasMaxLength(128).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.Kind, x.ProjectId, x.PeriodFrom });
            e.HasMany(x => x.Lines).WithOne()
                .HasForeignKey(x => new { x.CompanyId, x.CertificateId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.ToTable(t => t.HasCheckConstraint("CK_Certificates_Period", "\"PeriodTo\" >= \"PeriodFrom\""));
        });

        model.Entity<CertificateLine>(e =>
        {
            Tenant(e);
            e.Property(x => x.Description).HasMaxLength(256).IsRequired();
            e.Property(x => x.Unit).HasMaxLength(32).IsRequired();
            e.Property(x => x.Quantity).HasPrecision(18, 3);
            e.HasIndex(x => new { x.CompanyId, x.CertificateId, x.SortOrder });
        });

        model.Entity<FiscalPeriod>(e =>
        {
            Tenant(e);
            e.HasIndex(x => new { x.CompanyId, x.Year, x.Month }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("CK_FiscalPeriods_Month", "\"Month\" BETWEEN 1 AND 12"));
        });

        model.Entity<DocumentSequence>(e =>
        {
            e.HasKey(x => new { x.CompanyId, x.DocType, x.Year });
            e.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId);
        });

        model.Entity<JournalEntry>(e =>
        {
            Tenant(e);
            e.HasOne<Document>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.DocumentId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<JournalEntry>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ReversesEntryId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasMany(x => x.Lines).WithOne()
                .HasForeignKey(x => new { x.CompanyId, x.EntryId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasIndex(x => new { x.CompanyId, x.DocumentId, x.EntryPurpose }).IsUnique();
            e.HasIndex(x => new { x.CompanyId, x.ReversesEntryId }).IsUnique();
        });

        model.Entity<JournalLine>(e =>
        {
            Tenant(e);
            e.HasOne<Account>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.AccountId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.HasOne<Project>().WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.ProjectId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
            e.ToTable(t => t.HasCheckConstraint("CK_JournalLines_OneSide",
                "(\"Debit\" > 0 AND \"Credit\" = 0) OR (\"Credit\" > 0 AND \"Debit\" = 0)"));
        });

        model.Entity<Role>(e =>
        {
            Tenant(e);
            e.Property(x => x.Name).HasMaxLength(64).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.Name }).IsUnique();
        });

        model.Entity<AppUser>(e =>
        {
            Tenant(e);
            e.Property(x => x.UserName).HasMaxLength(64).IsRequired();
            e.Property(x => x.NormalizedUserName).HasMaxLength(64).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(128).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(256).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.NormalizedUserName }).IsUnique();
            e.HasOne(x => x.Role).WithMany()
                .HasForeignKey(x => new { x.CompanyId, x.RoleId })
                .HasPrincipalKey(x => new { x.CompanyId, x.Id });
        });

        model.Entity<AuditEntry>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.UserName).HasMaxLength(64).IsRequired();
            e.Property(x => x.EntityType).HasMaxLength(64).IsRequired();
            e.Property(x => x.Details).HasMaxLength(1024);
            e.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId);
            e.HasIndex(x => new { x.OccurredAtUtc });
            e.HasIndex(x => new { x.Action, x.OccurredAtUtc });
        });

        model.Entity<Installation>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId);
        });

        // لا يوجد Cascade Delete في أي علاقة.
        foreach (var fk in model.Model.GetEntityTypes().SelectMany(t => t.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.Restrict;
    }

    private static void Tenant<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> e)
        where T : Entity
    {
        e.HasKey(x => x.Id);
        e.HasAlternateKey(x => new { x.CompanyId, x.Id });
        e.Property(x => x.Version).IsConcurrencyToken();
        e.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        BumpVersions();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        BumpVersions();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private void BumpVersions()
    {
        foreach (var entry in ChangeTracker.Entries<Entity>().Where(e => e.State == EntityState.Modified))
            entry.Entity.Version++;
    }
}
