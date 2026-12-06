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
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<AttachmentBlob> AttachmentBlobs => Set<AttachmentBlob>();
    public DbSet<DocumentAllocation> DocumentAllocations => Set<DocumentAllocation>();
    public DbSet<Partner> Partners => Set<Partner>();
    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
    public DbSet<Withholding> Withholdings => Set<Withholding>();
    public DbSet<BankStatementLine> BankStatementLines => Set<BankStatementLine>();
    public DbSet<JournalTemplateLine> JournalTemplateLines => Set<JournalTemplateLine>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<DateTimeOffset>().HaveConversion<ModelConventions.UtcIsoConverter>();
        builder.Properties<AccountCategory>().HaveConversion<ModelConventions.SnakeEnumConverter<AccountCategory>>().HaveMaxLength(20);
        builder.Properties<Side>().HaveConversion<ModelConventions.SnakeEnumConverter<Side>>().HaveMaxLength(10);
        builder.Properties<EntryType>().HaveConversion<ModelConventions.SnakeEnumConverter<EntryType>>().HaveMaxLength(20);
        builder.Properties<EntryStatus>().HaveConversion<ModelConventions.SnakeEnumConverter<EntryStatus>>().HaveMaxLength(20);
        builder.Properties<PeriodStatus>().HaveConversion<ModelConventions.SnakeEnumConverter<PeriodStatus>>().HaveMaxLength(10);
        builder.Properties<DocumentType>().HaveConversion<ModelConventions.SnakeEnumConverter<DocumentType>>().HaveMaxLength(20);
        builder.Properties<QuickEntryKind>().HaveConversion<ModelConventions.SnakeEnumConverter<QuickEntryKind>>().HaveMaxLength(10);
        builder.Properties<PaymentMethod>().HaveConversion<ModelConventions.SnakeEnumConverter<PaymentMethod>>().HaveMaxLength(20);
        builder.Properties<LittleLedger.Core.Withholding.IncomeType>().HaveConversion<ModelConventions.SnakeEnumConverter<LittleLedger.Core.Withholding.IncomeType>>().HaveMaxLength(20);
        builder.Properties<PartnerKind>().HaveConversion<ModelConventions.SnakeEnumConverter<PartnerKind>>().HaveMaxLength(10);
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
            e.Property(x => x.ReopenReason).HasMaxLength(200);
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
            // No foreign key to partners: lines saved before B4 may carry ids; the API validates new ones.
            e.HasIndex(x => x.PartnerId);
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

        b.Entity<Document>(e =>
        {
            e.ToTable("documents");
            e.Property(x => x.DocNo).HasMaxLength(20).IsRequired();
            e.HasIndex(x => x.DocNo).IsUnique();
            e.HasIndex(x => x.DocDate);
            e.HasIndex(x => x.EntryId);
            e.Property(x => x.CategoryCode).HasMaxLength(30);
            e.Property(x => x.CounterpartyName).HasMaxLength(QuickEntryRules.MaxCounterpartyLength);
            e.Property(x => x.Note).HasMaxLength(QuickEntryRules.MaxNoteLength);
            e.Property(x => x.InvoiceNo).HasMaxLength(10);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.VoidReason).HasMaxLength(200);
            e.HasIndex(x => x.PartnerId);
            e.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Partner>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Allocations).WithOne().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DocumentAllocation>(e =>
        {
            e.ToTable("document_allocations");
            e.HasIndex(x => new { x.DocumentId, x.LineNo }).IsUnique();
            e.HasIndex(x => x.JournalLineId);
            e.HasOne<JournalLine>().WithMany().HasForeignKey(x => x.JournalLineId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Withholding>(e =>
        {
            e.ToTable("withholdings");
            e.Property(x => x.PayeeName).HasMaxLength(50).IsRequired();
            e.Property(x => x.PayeeIdEnc).IsRequired();
            e.Property(x => x.PayeeIdMasked).HasMaxLength(10).IsRequired();
            e.Property(x => x.PayeeAddress).HasMaxLength(100).IsRequired();
            e.Property(x => x.PeriodFrom).HasMaxLength(7).IsRequired();
            e.Property(x => x.PeriodTo).HasMaxLength(7).IsRequired();
            e.Property(x => x.DetailCode).HasMaxLength(12);
            e.HasIndex(x => x.DocumentId).IsUnique();
            e.HasIndex(x => x.PayDate);
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<BankAccount>(e =>
        {
            e.ToTable("bank_accounts");
            e.Property(x => x.Name).HasMaxLength(60).IsRequired();
            e.Property(x => x.BankCode).HasMaxLength(7).IsRequired();
            e.Property(x => x.AccountNoEnc).IsRequired();
            e.Property(x => x.AccountNoLast4).HasMaxLength(4).IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<BankStatementLine>(e =>
        {
            e.ToTable("bank_statement_lines");
            e.Property(x => x.Description).HasMaxLength(200);
            e.HasIndex(x => new { x.BankAccountId, x.TxnDate });
            e.HasIndex(x => x.MatchedDocumentId);
            e.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.MatchedDocumentId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Partner>(e =>
        {
            e.ToTable("partners");
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.TaxId).HasMaxLength(8);
            e.Property(x => x.Contact).HasMaxLength(60);
            e.Property(x => x.Phone).HasMaxLength(30);
            e.Property(x => x.Email).HasMaxLength(254);
            e.Property(x => x.Address).HasMaxLength(200);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.Name);
        });

        b.Entity<Attachment>(e =>
        {
            e.ToTable("attachments");
            e.Property(x => x.Entity).HasMaxLength(30).IsRequired();
            e.Property(x => x.FileName).HasMaxLength(200).IsRequired();
            e.Property(x => x.Mime).HasMaxLength(100).IsRequired();
            e.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            e.HasIndex(x => new { x.Entity, x.EntityId });
            e.HasIndex(x => x.Sha256);
            e.HasOne<AttachmentBlob>().WithMany().HasForeignKey(x => x.Sha256).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<AttachmentBlob>(e =>
        {
            e.ToTable("attachment_blobs");
            e.HasKey(x => x.Sha256);
            e.Property(x => x.Sha256).HasMaxLength(64);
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
