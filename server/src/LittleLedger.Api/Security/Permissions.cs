using LittleLedger.Api.Infrastructure;
using LittleLedger.Core.Domain;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Security;

/// <summary>Where a permission must be held.</summary>
public enum PermissionScope
{
    /// <summary>In the company named by the route value <c>cid</c> (company resources).</summary>
    RouteCompany,

    /// <summary>
    /// In any company the user belongs to (system-wide resources: users, roles, the
    /// company list). See docs/00-decisions.md.
    /// </summary>
    AnyCompany,
}

/// <summary>Endpoint metadata: the module.action an endpoint needs (04-api.md 權限欄).</summary>
/// <param name="AllowWhenNoCompanies">
/// Setup wizard step 3: before any company exists nobody can hold a role, so the first
/// company may be created by the signed-in setup administrator.
/// </param>
public sealed record PermissionRequirement(string Module, PermissionAction Action, PermissionScope Scope, bool AllowWhenNoCompanies = false)
{
    public override string ToString() => $"{Module}.{SnakeCase.Of(Action)}";
}

/// <summary>Endpoint metadata: any signed-in user may call it (own account, own session).</summary>
public sealed class SignedInOnlyAttribute : Attribute;

public sealed class PermissionService(SystemDbContext db)
{
    public Task<bool> HasAsync(Guid userId, string module, PermissionAction action, Guid? companyId, CancellationToken ct = default) =>
        db.UserCompanyRoles
            .Where(r => r.UserId == userId && (companyId == null || r.CompanyId == companyId))
            .AnyAsync(r => db.RolePermissions.Any(p => p.RoleId == r.RoleId && p.Module == module && p.Action == action), ct);

    public Task<bool> IsMemberAsync(Guid userId, Guid companyId, CancellationToken ct = default) =>
        db.UserCompanyRoles.AnyAsync(r => r.UserId == userId && r.CompanyId == companyId, ct);

    public async Task EnsureAsync(Guid userId, string module, PermissionAction action, Guid? companyId, CancellationToken ct = default)
    {
        if (!await HasAsync(userId, module, action, companyId, ct)) throw Forbidden(module, action);
    }

    public static ApiException Forbidden(string module, PermissionAction action) =>
        new(StatusCodes.Status403Forbidden, "FORBIDDEN", "沒有權限",
            $"您的角色沒有「{Modules.DisplayName(module)}－{Modules.DisplayName(action)}」權限。如需權限，請洽系統管理員。",
            new Dictionary<string, object?> { ["permission"] = $"{module}.{SnakeCase.Of(action)}" });
}

/// <summary>Checks the endpoint's <see cref="PermissionRequirement"/> on the server for every call.</summary>
public sealed class PermissionFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var requirement = http.GetEndpoint()?.Metadata.GetMetadata<PermissionRequirement>()
                          ?? throw new InvalidOperationException("PermissionFilter without a PermissionRequirement.");
        var userId = http.User.RequiredUserId();
        Guid? companyId = null;
        if (requirement.Scope == PermissionScope.RouteCompany)
        {
            // Unknown or foreign company ids get the same 403, so ids cannot be probed.
            if (!Guid.TryParse(http.Request.RouteValues["cid"]?.ToString(), out var cid))
                throw PermissionService.Forbidden(requirement.Module, requirement.Action);
            companyId = cid;
        }

        if (requirement.AllowWhenNoCompanies &&
            !await http.RequestServices.GetRequiredService<SystemDbContext>().Companies.AnyAsync(http.RequestAborted))
            return await next(context);

        var permissions = http.RequestServices.GetRequiredService<PermissionService>();
        await permissions.EnsureAsync(userId, requirement.Module, requirement.Action, companyId, http.RequestAborted);
        return await next(context);
    }
}

public static class PermissionEndpointExtensions
{
    public static TBuilder RequirePermission<TBuilder>(
        this TBuilder builder, string module, PermissionAction action, PermissionScope scope = PermissionScope.RouteCompany,
        bool allowWhenNoCompanies = false)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new PermissionRequirement(module, action, scope, allowWhenNoCompanies));
        builder.AddEndpointFilter<TBuilder, PermissionFilter>();
        return builder;
    }

    /// <summary>For endpoints about the caller's own account; no module permission needed.</summary>
    public static TBuilder RequireSignedIn<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new SignedInOnlyAttribute());
}

public static class AdministratorGuard
{
    /// <summary>
    /// Every company must keep at least one active user with system.update, otherwise nobody
    /// could manage users or permissions any more. Call after the change, inside the transaction.
    /// </summary>
    public static async Task EnsureCompaniesKeepAdministratorAsync(SystemDbContext db, IEnumerable<Guid> companyIds, CancellationToken ct)
    {
        foreach (var cid in companyIds.Distinct())
        {
            var hasAdmin = await db.UserCompanyRoles
                .Where(r => r.CompanyId == cid)
                .Where(r => db.Users.Any(u => u.Id == r.UserId && u.Status == UserStatus.Active))
                .AnyAsync(r => db.RolePermissions.Any(p =>
                    p.RoleId == r.RoleId && p.Module == Modules.System && p.Action == PermissionAction.Update), ct);
            if (!hasAdmin)
                throw new ApiException(StatusCodes.Status409Conflict, "LAST_ADMINISTRATOR", "不能移除最後一位系統管理員",
                    "這項變更會讓公司沒有任何可以管理使用者與權限的人。請先指派另一位使用者為系統管理員，再進行變更。");
        }
    }
}
