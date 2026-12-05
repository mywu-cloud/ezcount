using LittleLedger.Core.Domain;
using LittleLedger.Data.SystemDb;

namespace LittleLedger.Api.Features.Users;

public sealed record CreateUserInput(string? Username, string? DisplayName, string? Email, string? Password);

public sealed record ResetPasswordInput(string? TemporaryPassword);

public sealed record UpdateUserInput(string? DisplayName, string? Email, UserStatus? Status, DateOnly? ExpiresAt);

public sealed record CompanyRoleInput(
    Guid? RoleId,
    IReadOnlyList<Guid>? DeptScope,
    IReadOnlyList<Guid>? WarehouseScope,
    decimal? ApproveLimit,
    bool? CanViewSensitive);

public sealed record CompanyRoleDto(
    Guid CompanyId,
    Guid RoleId,
    IReadOnlyList<Guid>? DeptScope,
    IReadOnlyList<Guid>? WarehouseScope,
    decimal? ApproveLimit,
    bool CanViewSensitive,
    int Version)
{
    public static CompanyRoleDto From(UserCompanyRole r) => new(
        r.CompanyId, r.RoleId, Scope.Read(r.DeptScope), Scope.Read(r.WarehouseScope), r.ApproveLimit, r.CanViewSensitive, r.Version);
}

/// <summary>Never exposes the password hash or TOTP secret.</summary>
public sealed record UserDto(
    Guid Id,
    string Username,
    string DisplayName,
    string? Email,
    UserStatus Status,
    DateOnly? ExpiresAt,
    bool MustChangePassword,
    bool TotpEnabled,
    IReadOnlyList<CompanyRoleDto> Companies,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static UserDto From(User u) => new(
        u.Id, u.Username, u.DisplayName, u.Email, u.Status, u.ExpiresAt, u.MustChangePassword, u.TotpSecretEnc is not null,
        u.CompanyRoles.OrderBy(r => r.CompanyId).Select(CompanyRoleDto.From).ToList(), u.Version, u.CreatedAt, u.UpdatedAt);
}

internal static class Scope
{
    public static string? Write(IReadOnlyList<Guid>? ids) =>
        ids is null ? null : System.Text.Json.JsonSerializer.Serialize(ids.Distinct().Order());

    public static IReadOnlyList<Guid>? Read(string? json) =>
        json is null ? null : System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(json);
}
