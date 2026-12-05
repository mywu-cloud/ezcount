using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Backup;
using LittleLedger.Core.Domain;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.TaxParams;

public sealed record TaxParamDto(string Key, JsonElement Value, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string Source, string PackageId);

public sealed record TaxParamPackageDto(string PackageId, DateTimeOffset IssuedAt, DateTimeOffset InstalledAt, string Origin, string Description, int ParamCount);

/// <summary>
/// Regulated parameters. Reading is open to every signed-in user (public law, needed by every
/// calculation); importing an update package needs system.update.
/// </summary>
public static class TaxParamEndpoints
{
    public const int MaxPackageBytes = 1024 * 1024;

    public static IEndpointRouteBuilder MapTaxParamEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/tax-params").WithTags("TaxParams");
        group.MapGet("/", ListAsync).RequireSignedIn();
        group.MapGet("/packages", PackagesAsync).RequireSignedIn();
        group.MapPost("/packages", ImportAsync).RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany);
        group.MapGet("/{key}", GetAsync).RequireSignedIn();
        group.MapGet("/{key}/history", HistoryAsync).RequireSignedIn();
        return app;
    }

    /// <summary>Every parameter in force on ?date=YYYY-MM-DD (default: today in Taiwan).</summary>
    private static async Task<IResult> ListAsync(SystemDbContext db, TimeProvider clock, CancellationToken ct, string? date = null)
    {
        var day = ParseDate(date, clock);
        var rows = await db.TaxParams.AsNoTracking().ToListAsync(ct);
        return Results.Ok(rows.Where(r => r.EffectiveFrom <= day && (r.EffectiveTo == null || day <= r.EffectiveTo))
            .GroupBy(r => r.Key).Select(g => g.MaxBy(r => r.EffectiveFrom)!)
            .OrderBy(r => r.Key, StringComparer.Ordinal).Select(Dto));
    }

    private static async Task<IResult> GetAsync(string key, TaxParamService service, SystemDbContext db, TimeProvider clock, CancellationToken ct, string? date = null)
    {
        var day = ParseDate(date, clock);
        var row = await db.TaxParams.AsNoTracking().Where(r => r.Key == key && r.EffectiveFrom <= day && (r.EffectiveTo == null || day <= r.EffectiveTo))
            .OrderByDescending(r => r.EffectiveFrom).FirstOrDefaultAsync(ct);
        return row is null ? throw TaxParamService.MissingParam(key, day) : Results.Ok(Dto(row));
    }

    private static async Task<IResult> HistoryAsync(string key, SystemDbContext db, CancellationToken ct)
    {
        var rows = await db.TaxParams.AsNoTracking().Where(r => r.Key == key).ToListAsync(ct);
        if (rows.Count == 0) throw ApiErrors.NotFound("法規參數");
        return Results.Ok(rows.OrderBy(r => r.EffectiveFrom).Select(Dto));
    }

    /// <summary>Installed packages, newest first; the first is the 「法規參數版本」 in the status bar.</summary>
    private static async Task<IResult> PackagesAsync(SystemDbContext db, CancellationToken ct)
    {
        var list = await db.TaxParamPackages.AsNoTracking().ToListAsync(ct);
        return Results.Ok(list.OrderByDescending(p => p.IssuedAt).ThenByDescending(p => p.InstalledAt)
            .Select(p => new TaxParamPackageDto(p.PackageId, p.IssuedAt, p.InstalledAt, p.Origin, p.Description, p.ParamCount)));
    }

    /// <summary>Body: the .lltax file as sent by the publisher (application/json).</summary>
    private static async Task<IResult> ImportAsync(HttpRequest request, ClaimsPrincipal principal, TaxParamService service, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, ct);
        if (buffer.Length == 0 || buffer.Length > MaxPackageBytes)
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["file"] = ["請選擇官方提供的法規參數更新包（.lltax）。"] });
        var result = await service.ImportAsync(buffer.ToArray(), principal.RequiredUserId(), ct);
        return Results.Ok(result);
    }

    private static DateOnly ParseDate(string? value, TimeProvider clock)
    {
        if (string.IsNullOrWhiteSpace(value)) return BackupPolicy.LocalDate(clock.GetUtcNow());
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        throw new ValidationFailedException(new Dictionary<string, string[]> { ["date"] = ["日期請用 YYYY-MM-DD 格式，例如 2026-01-01。"] });
    }

    private static TaxParamDto Dto(TaxParamRow r) =>
        new(r.Key, JsonDocument.Parse(r.Value).RootElement.Clone(), r.EffectiveFrom, r.EffectiveTo, r.Source, r.PackageId);
}
