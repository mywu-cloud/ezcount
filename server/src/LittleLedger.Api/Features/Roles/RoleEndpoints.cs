using System.Security.Claims;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Domain;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Roles;

public sealed record PermissionDto(string Module, PermissionAction Action);

public sealed record RoleDto(Guid Id, string Name, bool IsBuiltin, string Description, IReadOnlyList<PermissionDto> Permissions, int Version)
{
    public static RoleDto From(Role r) => new(r.Id, r.Name, r.IsBuiltin, r.Description,
        r.Permissions
            .OrderBy(p => Modules.All.ToList().IndexOf(p.Module)).ThenBy(p => p.Action)
            .Select(p => new PermissionDto(p.Module, p.Action)).ToList(),
        r.Version);
}

public sealed record CreateRoleInput(string? Name, string? Description, IReadOnlyList<PermissionDto>? Permissions);

public sealed record RolePermissionsInput(IReadOnlyList<PermissionDto>? Permissions);

/// <summary>
/// Roles and the permission matrix (system.update). Built-in roles are read-only; to
/// adjust one, create a custom role from it (see docs/00-decisions.md).
/// </summary>
public static class RoleEndpoints
{
    public static IEndpointRouteBuilder MapRoleEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/roles").WithTags("Roles");
        group.MapGet("/", ListAsync).RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany);
        group.MapPost("/", CreateAsync).RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany);
        group.MapPut("/{id:guid}/permissions", UpdatePermissionsAsync)
            .RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany);
        return app;
    }

    private static async Task<IResult> ListAsync(SystemDbContext db, CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking().Include(r => r.Permissions).ToListAsync(ct);
        return Results.Ok(roles.OrderByDescending(r => r.IsBuiltin).ThenBy(r => r.Id).Select(RoleDto.From));
    }

    private static async Task<IResult> CreateAsync(
        CreateRoleInput input, ClaimsPrincipal principal, SystemDbContext db, AuditWriter audit, HttpResponse response, CancellationToken ct)
    {
        var name = input.Name?.Trim();
        var permissions = ValidatePermissions(input.Permissions, new Validator()
            .Required(name, "name", "角色名稱", 50)
            .Optional(input.Description, "description", "說明", 200));

        var role = await db.InWriteTransactionAsync(async () =>
        {
            if (await db.Roles.AnyAsync(r => r.Name == name, ct))
                throw new ValidationFailedException(new Dictionary<string, string[]> { ["name"] = ["已有相同名稱的角色，請換一個名稱。"] });
            var entity = new Role
            {
                Id = Guid.CreateVersion7(),
                Name = name!,
                Description = Validator.Clean(input.Description) ?? "",
                IsBuiltin = false,
                Permissions = permissions.Select(p => new RolePermission { Module = p.Module, Action = p.Action }).ToList(),
            };
            db.Roles.Add(entity);
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("create", "role", entity.Id.ToString(), null, RoleDto.From(entity), userId: principal.UserId(), ct: ct);
            return entity;
        }, ct);

        Versioning.SetETag(response, role.Version);
        return Results.Created($"/api/v1/roles/{role.Id}", RoleDto.From(role));
    }

    private static async Task<IResult> UpdatePermissionsAsync(
        Guid id, RolePermissionsInput input, ClaimsPrincipal principal, SystemDbContext db, AuditWriter audit,
        HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        var expectedVersion = Versioning.RequireIfMatch(request);
        var permissions = ValidatePermissions(input.Permissions, new Validator());

        var role = await db.InWriteTransactionAsync(async () =>
        {
            var entity = await db.Roles.Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Id == id, ct)
                         ?? throw ApiErrors.NotFound("角色");
            if (entity.IsBuiltin)
                throw new ApiException(StatusCodes.Status409Conflict, "BUILTIN_ROLE_READONLY", "預設角色不能修改",
                    "7 個預設角色的權限固定不變。請新增自訂角色，勾選需要的權限後再指派給使用者。");
            if (entity.Version != expectedVersion) throw ApiErrors.VersionConflict();

            var before = RoleDto.From(entity);
            db.RolePermissions.RemoveRange(entity.Permissions);
            await db.SaveChangesAsync(ct);
            entity.Permissions = permissions.Select(p => new RolePermission { RoleId = id, Module = p.Module, Action = p.Action }).ToList();
            entity.Version++;
            await db.SaveChangesAsync(ct);

            var companies = await db.UserCompanyRoles.Where(r => r.RoleId == id).Select(r => r.CompanyId).ToListAsync(ct);
            await AdministratorGuard.EnsureCompaniesKeepAdministratorAsync(db, companies, ct);
            await audit.AppendAsync("update", "role", id.ToString(), before, RoleDto.From(entity), userId: principal.UserId(), ct: ct);
            return entity;
        }, ct);

        Versioning.SetETag(response, role.Version);
        return Results.Ok(RoleDto.From(role));
    }

    private static List<PermissionDto> ValidatePermissions(IReadOnlyList<PermissionDto>? permissions, Validator v)
    {
        if (permissions is null) v.Add("permissions", "請提供權限清單（可為空陣列）。");
        foreach (var p in permissions ?? [])
        {
            if (!Modules.IsKnown(p.Module))
                v.Add("permissions", $"「{p.Module}」不是有效的模組，可用值：{string.Join("、", Modules.All)}。");
        }
        v.ThrowIfInvalid();
        return permissions!.Distinct().ToList();
    }
}
