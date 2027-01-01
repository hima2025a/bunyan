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
