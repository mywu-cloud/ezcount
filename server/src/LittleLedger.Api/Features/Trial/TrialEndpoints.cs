using System.Security.Claims;
using LittleLedger.Api.Features.Accounts;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Trial;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;

namespace LittleLedger.Api.Features.Trial;

public sealed record TrialStatusDto(Edition Edition, int Used, int? Limit, int? Remaining, bool Warning, bool Full)
{
    public static TrialStatusDto From(TrialStatus s) => new(s.Edition, s.Used, s.Limit, s.Remaining, s.IsWarning, s.IsFull);
}

public static class TrialEndpoints
{
    public static IEndpointRouteBuilder MapTrialEndpoints(this IEndpointRouteBuilder app)
    {
        // 04-api.md: 登入即可 — any member of the company (status bar, dashboard).
        app.MapGet("/api/v1/companies/{cid:guid}/trial-status", GetAsync).WithTags("Trial").RequireSignedIn();
        return app;
    }

    private static async Task<IResult> GetAsync(
        Guid cid, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, PermissionService permissions,
        IEditionProvider editions, CancellationToken ct)
    {
        if (!await permissions.IsMemberAsync(principal.RequiredUserId(), cid, ct))
            throw PermissionService.Forbidden(Modules.System, PermissionAction.View);
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct);
        var status = TrialGuard.Status(await editions.GetCurrentEditionAsync(ct), await TrialCounter.CountAsync(book, ct));
        return Results.Ok(TrialStatusDto.From(status));
    }
}
