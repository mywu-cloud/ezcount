using LittleLedger.Core.Domain;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Roles;

public sealed record PermissionDto(string Module, PermissionAction Action);

public sealed record RoleDto(Guid Id, string Name, bool IsBuiltin, string Description, IReadOnlyList<PermissionDto> Permissions);

// Read-only for now; editing roles and the permission matrix is not assigned to A3
// (see docs/00-decisions.md).
public static class RoleEndpoints
{
    public static IEndpointRouteBuilder MapRoleEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/roles", ListAsync).WithTags("Roles");
        return app;
    }

    private static async Task<IResult> ListAsync(SystemDbContext db, CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking().Include(r => r.Permissions).ToListAsync(ct);
        return Results.Ok(roles
            .OrderByDescending(r => r.IsBuiltin).ThenBy(r => r.Id)
            .Select(r => new RoleDto(r.Id, r.Name, r.IsBuiltin, r.Description,
                r.Permissions
                    .OrderBy(p => Array.IndexOf(Modules.All.ToArray(), p.Module)).ThenBy(p => p.Action)
                    .Select(p => new PermissionDto(p.Module, p.Action)).ToList())));
    }
}
