using LittleLedger.Core.Accounting;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Data.CompanyDb;

/// <summary>A company's book (帳套庫): one SQLite file per company, holding its accounting data.</summary>
public sealed class CompanyDbContext(DbContextOptions<CompanyDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<DateTimeOffset>().HaveConversion<ModelConventions.UtcIsoConverter>();
        builder.Properties<AccountCategory>().HaveConversion<ModelConventions.SnakeEnumConverter<AccountCategory>>().HaveMaxLength(20);
        builder.Properties<Side>().HaveConversion<ModelConventions.SnakeEnumConverter<Side>>().HaveMaxLength(10);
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
