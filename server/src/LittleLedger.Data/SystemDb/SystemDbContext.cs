using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LittleLedger.Data.SystemDb;

/// <summary>System database (system.db): users, permissions, company list, licences and the audit log.</summary>
public sealed class SystemDbContext(DbContextOptions<SystemDbContext> options) : DbContext(options)
{
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserCompanyRole> UserCompanyRoles => Set<UserCompanyRole>();
    public DbSet<License> Licenses => Set<License>();
    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();
    public DbSet<BackupRecord> Backups => Set<BackupRecord>();
    public DbSet<TaxParamRow> TaxParams => Set<TaxParamRow>();
    public DbSet<TaxParamPackageRecord> TaxParamPackages => Set<TaxParamPackageRecord>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // ISO 8601 UTC text, sortable as text (03-data-model.md: SQLite stores ISO 8601 UTC).
        builder.Properties<DateTimeOffset>().HaveConversion<ModelConventions.UtcIsoConverter>();
        builder.Properties<OrgType>().HaveConversion<ModelConventions.SnakeEnumConverter<OrgType>>().HaveMaxLength(20);
        builder.Properties<VatType>().HaveConversion<ModelConventions.SnakeEnumConverter<VatType>>().HaveMaxLength(20);
        builder.Properties<Edition>().HaveConversion<ModelConventions.SnakeEnumConverter<Edition>>().HaveMaxLength(20);
        builder.Properties<UserStatus>().HaveConversion<ModelConventions.SnakeEnumConverter<UserStatus>>().HaveMaxLength(20);
        builder.Properties<LicenseModel>().HaveConversion<ModelConventions.SnakeEnumConverter<LicenseModel>>().HaveMaxLength(20);
        builder.Properties<LittleLedger.Core.Backup.BackupKind>().HaveConversion<ModelConventions.SnakeEnumConverter<LittleLedger.Core.Backup.BackupKind>>().HaveMaxLength(20);
        builder.Properties<PermissionAction>().HaveConversion<ModelConventions.SnakeEnumConverter<PermissionAction>>().HaveMaxLength(20);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Company>(e =>
        {
            e.ToTable("companies");
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.ShortName).HasMaxLength(20).IsRequired();
            e.Property(x => x.TaxId).HasMaxLength(8).IsFixedLength();
            e.Property(x => x.TaxRegNo).HasMaxLength(9).IsFixedLength();
            e.Property(x => x.OwnerName).HasMaxLength(100);
            e.Property(x => x.Phone).HasMaxLength(30);
            e.Property(x => x.Address).HasMaxLength(200);
            e.Property(x => x.StartPeriod).HasMaxLength(7).IsFixedLength().IsRequired();
            e.Property(x => x.DbLocation).IsRequired();
            e.Property(x => x.BackupKeyId).HasMaxLength(16);
            e.Property(x => x.BackupScheduleEnabled).HasDefaultValue(true);
            e.Property(x => x.EnforceSeparationOfDuties).HasDefaultValue(true);
            e.HasIndex(x => x.SandboxOf);
            Track(e);
        });

        b.Entity<User>(e =>
        {
            e.ToTable("users");
            e.Property(x => x.Username).HasMaxLength(50).IsRequired().UseCollation("NOCASE");
            e.HasIndex(x => x.Username).IsUnique();
            e.Property(x => x.DisplayName).HasMaxLength(50).IsRequired();
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.PasswordHash).IsRequired();
            e.HasMany(x => x.CompanyRoles).WithOne().HasForeignKey(x => x.UserId);
            Track(e);
        });

        b.Entity<Role>(e =>
        {
            e.ToTable("roles");
            e.Property(x => x.Name).HasMaxLength(50).IsRequired();
            e.Property(x => x.Name).UseCollation("NOCASE");
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Description).HasMaxLength(200);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasMany(x => x.Permissions).WithOne().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
            e.HasData(BuiltInRoles.All.Select(r => new Role
            {
                Id = r.Id, Name = r.Name, IsBuiltin = true, Description = r.Description, Version = 1,
            }));
        });

        b.Entity<RolePermission>(e =>
        {
            e.ToTable("role_permissions");
            e.HasKey(x => new { x.RoleId, x.Module, x.Action });
            e.Property(x => x.Module).HasMaxLength(30);
            e.HasData(BuiltInRoles.All.SelectMany(r => r.Permissions.Select(p => new RolePermission
            {
                RoleId = r.Id, Module = p.Module, Action = p.Action,
            })));
        });

        b.Entity<UserCompanyRole>(e =>
        {
            e.ToTable("user_company_roles");
            e.HasKey(x => new { x.UserId, x.CompanyId });
            e.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId);
            e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.CompanyId);
            Track(e);
        });

        b.Entity<License>(e => e.ToTable("licenses"));

        b.Entity<AuditLogEntry>(e =>
        {
            e.ToTable("audit_log");
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Device).HasMaxLength(100);
            e.Property(x => x.Action).HasMaxLength(30);
            e.Property(x => x.Entity).HasMaxLength(50);
            e.Property(x => x.EntityId).HasMaxLength(64);
            e.Property(x => x.PrevHash).HasMaxLength(64).IsFixedLength();
            e.Property(x => x.Hash).HasMaxLength(64).IsFixedLength();
            e.HasIndex(x => new { x.Entity, x.EntityId });
            e.HasIndex(x => x.At);
        });

        b.Entity<BackupRecord>(e =>
        {
            e.ToTable("backups");
            e.Property(x => x.FileName).HasMaxLength(100).IsRequired();
            e.Property(x => x.Sha256).HasMaxLength(64).IsFixedLength();
            e.Property(x => x.KeyId).HasMaxLength(16);
            e.Property(x => x.SchemaVersion).HasMaxLength(150);
            e.Property(x => x.AppVersion).HasMaxLength(20);
            e.HasIndex(x => new { x.CompanyId, x.CreatedAt });
            e.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId);
        });

        b.Entity<TaxParamRow>(e =>
        {
            e.ToTable("tax_params");
            e.Property(x => x.Key).HasMaxLength(50).IsRequired();
            e.Property(x => x.Value).IsRequired();
            e.Property(x => x.Source).HasMaxLength(200).IsRequired();
            e.Property(x => x.PackageId).HasMaxLength(50).IsRequired();
            e.HasIndex(x => new { x.Key, x.EffectiveFrom }).IsUnique();
        });

        b.Entity<TaxParamPackageRecord>(e =>
        {
            e.ToTable("tax_param_packages");
            e.HasKey(x => x.PackageId);
            e.Property(x => x.PackageId).HasMaxLength(50);
            e.Property(x => x.Origin).HasMaxLength(10);
            e.Property(x => x.Description).HasMaxLength(200);
        });

        b.Entity<AuthSession>(e =>
        {
            e.ToTable("auth_sessions");
            e.Property(x => x.AccessTokenHash).HasMaxLength(64).IsFixedLength();
            e.Property(x => x.RefreshTokenHash).HasMaxLength(64).IsFixedLength();
            e.Property(x => x.PreviousRefreshTokenHash).HasMaxLength(64).IsFixedLength();
            e.Property(x => x.Device).HasMaxLength(100);
            e.Property(x => x.RevokedReason).HasMaxLength(50);
            e.HasIndex(x => x.AccessTokenHash).IsUnique();
            e.HasIndex(x => x.RefreshTokenHash).IsUnique();
            e.HasIndex(x => x.PreviousRefreshTokenHash);
            e.HasIndex(x => x.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
        });

        ModelConventions.ApplySnakeCaseNames(b);
    }

    private static void Track<T>(EntityTypeBuilder<T> e) where T : Tracked =>
        e.Property(x => x.Version).IsConcurrencyToken();
}
