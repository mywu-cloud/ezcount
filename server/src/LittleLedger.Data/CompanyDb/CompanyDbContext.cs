using LittleLedger.Core.Accounting;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Data.CompanyDb;

/// <summary>A company's book (帳套庫): one SQLite file per company, holding its accounting data.</summary>
public sealed class CompanyDbContext(DbContextOptions<CompanyDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Period> Periods => Set<Period>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<JournalTemplate> JournalTemplates => Set<JournalTemplate>();
    public DbSet<JournalTemplateLine> JournalTemplateLines => Set<JournalTemplateLine>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<DateTimeOffset>().HaveConversion<ModelConventions.UtcIsoConverter>();
        builder.Properties<AccountCategory>().HaveConversion<ModelConventions.SnakeEnumConverter<AccountCategory>>().HaveMaxLength(20);
        builder.Properties<Side>().HaveConversion<ModelConventions.SnakeEnumConverter<Side>>().HaveMaxLength(10);
        builder.Properties<EntryType>().HaveConversion<ModelConventions.SnakeEnumConverter<EntryType>>().HaveMaxLength(20);
        builder.Properties<EntryStatus>().HaveConversion<ModelConventions.SnakeEnumConverter<EntryStatus>>().HaveMaxLength(20);
        builder.Properties<PeriodStatus>().HaveConversion<ModelConventions.SnakeEnumConverter<PeriodStatus>>().HaveMaxLength(10);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Account>(e =>
        {
            e.ToTable("accounts");
            e.Property(x => x.Code).HasMaxLength(AccountRules.MaxCodeLength).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.Name).HasMaxLength(AccountRules.MaxNameLength).IsRequired();
            e.HasIndex(x => x.ParentId);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Version).IsConcurrencyToken();
        });

        b.Entity<Period>(e =>
        {
            e.ToTable("periods");
            e.HasIndex(x => new { x.Year, x.Month }).IsUnique();
        });

        b.Entity<JournalEntry>(e =>
        {
            e.ToTable("journal_entries");
            e.Property(x => x.EntryNo).HasMaxLength(20);
            e.HasIndex(x => x.EntryNo).IsUnique();
            e.Property(x => x.TempNo).HasMaxLength(20);
            e.Property(x => x.Memo).HasMaxLength(200);
            e.Property(x => x.SourceType).HasMaxLength(30);
            e.Property(x => x.VoidReason).HasMaxLength(200);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.EntryDate);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.CountsTowardTrial);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<JournalLine>(e =>
        {
            e.ToTable("journal_lines");
            e.Property(x => x.Memo).HasMaxLength(200);
            // SQLite stores decimals as TEXT (no REAL rounding); see docs/00-decisions.md (A3).
            e.HasIndex(x => new { x.EntryId, x.LineNo }).IsUnique();
            e.HasIndex(x => x.AccountId);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<JournalTemplate>(e =>
        {
            e.ToTable("journal_templates");
            e.Property(x => x.Name).HasMaxLength(JournalTemplateRules.MaxNameLength).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Memo).HasMaxLength(200);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<JournalTemplateLine>(e =>
        {
            e.ToTable("journal_template_lines");
            e.Property(x => x.Memo).HasMaxLength(200);
            e.HasIndex(x => new { x.TemplateId, x.LineNo }).IsUnique();
            e.HasIndex(x => x.AccountId);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        ModelConventions.ApplySnakeCaseNames(b);
    }
}

/// <summary>Used by `dotnet ef migrations` only.</summary>
public sealed class CompanyDbContextFactory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<CompanyDbContext>
{
    public CompanyDbContext CreateDbContext(string[] args)
    {
        SqliteSetup.EnsureInitialized();
        return
        new(new DbContextOptionsBuilder<CompanyDbContext>().UseSqlite("Data Source=design-time-book.db").Options);
    }
}
