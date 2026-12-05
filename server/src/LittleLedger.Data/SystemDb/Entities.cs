using LittleLedger.Core.Domain;

namespace LittleLedger.Data.SystemDb;

/// <summary>Common columns of business tables (03-data-model.md 「共通欄位」).</summary>
public abstract class Tracked
{
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Optimistic concurrency token; incremented on every update.</summary>
    public int Version { get; set; } = 1;
}

public sealed class Company : Tracked
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string ShortName { get; set; } = "";
    public string? TaxId { get; set; }
    public string? TaxRegNo { get; set; }
    public OrgType OrgType { get; set; }
    public VatType VatType { get; set; }
    public string? OwnerName { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public short FiscalStartMonth { get; set; } = 1;
    /// <summary>YYYY-MM; periods before it cannot be entered.</summary>
    public string StartPeriod { get; set; } = "";
    /// <summary>Cache of the licensed edition.</summary>
    public Edition Edition { get; set; }
    public string DbLocation { get; set; } = "";
    public string? LogoBlob { get; set; }
    public string? SealBlob { get; set; }

    /// <summary>Set on a restore-drill sandbox: the company whose backup it came from. Sandboxes are read-only.</summary>
    public Guid? SandboxOf { get; set; }

    /// <summary>Key id of the current backup password (null = no password set, so no backups yet).</summary>
    public string? BackupKeyId { get; set; }

    public bool BackupScheduleEnabled { get; set; } = true;

    /// <summary>職能分離: the creator of an entry may not approve it (05-ui-spec.md, default on, can be turned off).</summary>
    public bool EnforceSeparationOfDuties { get; set; } = true;
}

public sealed class User : Tracked
{
    public Guid Id { get; set; }
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Email { get; set; }
    public string PasswordHash { get; set; } = "";
    public string? TotpSecretEnc { get; set; }
    public bool MustChangePassword { get; set; }
    public UserStatus Status { get; set; }
    public DateOnly? ExpiresAt { get; set; }
    public short FailedLogins { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }

    public List<UserCompanyRole> CompanyRoles { get; set; } = [];
}

public sealed class Role
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsBuiltin { get; set; }
    public string Description { get; set; } = "";

    /// <summary>Optimistic concurrency token for permission matrix edits.</summary>
    public int Version { get; set; } = 1;

    public List<RolePermission> Permissions { get; set; } = [];
}

public sealed class RolePermission
{
    public Guid RoleId { get; set; }
    public string Module { get; set; } = "";
    public PermissionAction Action { get; set; }
}

public sealed class UserCompanyRole : Tracked
{
    public Guid UserId { get; set; }
    public Guid CompanyId { get; set; }
    public Guid RoleId { get; set; }
    /// <summary>JSON array of department ids; null = all.</summary>
    public string? DeptScope { get; set; }
    /// <summary>JSON array of warehouse ids; null = all.</summary>
    public string? WarehouseScope { get; set; }
    /// <summary>Single-document approval limit; null = unlimited.</summary>
    public decimal? ApproveLimit { get; set; }
    public bool CanViewSensitive { get; set; }

    public Role? Role { get; set; }
    public Company? Company { get; set; }
}

public sealed class License
{
    public Guid Id { get; set; }
    public string LicenseBlob { get; set; } = "";
    public Edition Edition { get; set; }
    public LicenseModel Model { get; set; }
    public short Seats { get; set; }
    public short MaxCompanies { get; set; }
    public DateOnly? ExpiresAt { get; set; }
    public DateOnly? UpdatesUntil { get; set; }
    public DateTimeOffset LastVerifiedAt { get; set; }
}

/// <summary>A backup file of one company's book (data folder backups/{company}/).</summary>
public sealed class BackupRecord
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public LittleLedger.Core.Backup.BackupKind Kind { get; set; }
    public string FileName { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string KeyId { get; set; } = "";
    public string SchemaVersion { get; set; } = "";
    public string AppVersion { get; set; } = "";
}

/// <summary>Append-only; protected by database triggers.</summary>
public sealed class AuditLogEntry
{
    public long Id { get; set; }
    public Guid? CompanyId { get; set; }
    public Guid? UserId { get; set; }
    public DateTimeOffset At { get; set; }
    public string Device { get; set; } = "";
    public string Action { get; set; } = "";
    public string Entity { get; set; } = "";
    public string? EntityId { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
    public string PrevHash { get; set; } = "";
    public string Hash { get; set; } = "";
}

/// <summary>
/// Login session with opaque access and refresh tokens (only their SHA-256 hashes are stored).
/// Refresh rotates both tokens; presenting a previous refresh token revokes the session.
/// </summary>
public sealed class AuthSession
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string AccessTokenHash { get; set; } = "";
    public DateTimeOffset AccessExpiresAt { get; set; }
    public string RefreshTokenHash { get; set; } = "";
    public string? PreviousRefreshTokenHash { get; set; }
    public DateTimeOffset RefreshExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string Device { get; set; } = "";
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevokedReason { get; set; }
}

/// <summary>tax_params: a regulated value for a period. Global (same law for every company).</summary>
public sealed class TaxParamRow
{
    public Guid Id { get; set; }
    public string Key { get; set; } = "";
    /// <summary>JSON; decimals as strings.</summary>
    public string Value { get; set; } = "";
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string Source { get; set; } = "";
    /// <summary>Package that last set this row.</summary>
    public string PackageId { get; set; } = "";
}

/// <summary>An installed tax-parameter package (built into the program or imported).</summary>
public sealed class TaxParamPackageRecord
{
    public string PackageId { get; set; } = "";
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset InstalledAt { get; set; }
    public Guid? InstalledBy { get; set; }
    /// <summary>builtin | import</summary>
    public string Origin { get; set; } = "";
    public string Description { get; set; } = "";
    public int ParamCount { get; set; }
}
