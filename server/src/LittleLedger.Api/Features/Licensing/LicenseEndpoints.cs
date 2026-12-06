using System.Security.Claims;
using LittleLedger.Api.Features.Trial;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Realtime;
using LittleLedger.Api.Security;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Licensing;
using LittleLedger.Core.Trial;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Licensing;

public sealed record LicenseStatusDto(
    Edition Edition, bool Licensed, string? Problem, string? LicenseId, Edition? LicensedEdition, string? Licensee, string? TaxId,
    int? Seats, int? Books, DateTimeOffset? IssuedAt, DateOnly? ExpiresAt, DateOnly? UpdatesUntil)
{
    public static LicenseStatusDto From(LicenseState s) => new(
        s.Edition, s.Edition != Edition.Trial, s.Problem, s.License?.LicenseId, s.License?.Edition, s.License?.Licensee, s.License?.TaxId,
        s.License?.Seats, s.License?.Books, s.License?.IssuedAt, s.License?.ExpiresAt, s.License?.UpdatesUntil);
}

/// <summary>
/// 授權與升級 (T2): <c>GET /license</c> shows what the installation runs as; <c>POST /license/activate</c>
/// imports a licence file (multipart field <c>file</c>; online exchange of a serial number comes later).
/// Upgrading lifts the trial limits at once and leaves every record as it was.
/// </summary>
public static class LicenseEndpoints
{
    public static IEndpointRouteBuilder MapLicenseEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/license").WithTags("License");
        g.MapGet("/", (LicenseService licenses) => Results.Ok(LicenseStatusDto.From(licenses.GetState())))
            .RequirePermission(Modules.System, PermissionAction.View, PermissionScope.AnyCompany);
        g.MapPost("/activate", ActivateAsync).RequirePermission(Modules.System, PermissionAction.Update, PermissionScope.AnyCompany);
        return app;
    }

    private static async Task<IResult> ActivateAsync(
        HttpRequest request, ClaimsPrincipal principal, LicenseService licenses, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        Notifier notifier, TimeProvider clock, CancellationToken ct)
    {
        // Read the form here, after the permission filter.
        var file = request.HasFormContentType ? (await request.ReadFormAsync(ct)).Files["file"] : null;
        if (file is null || file.Length == 0)
            throw new ApiException(StatusCodes.Status400BadRequest, "FILE_REQUIRED", "沒有收到授權檔", "請選擇小帳房寄給您的授權檔（副檔名 .lllic）。");
        if (file.Length > LicenseFile.MaxFileBytes)
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, "LICENSE_INVALID", "這不是小帳房的授權檔", "請確認收到的檔案（副檔名 .lllic）。");
        byte[] bytes;
        using (var ms = new MemoryStream())
        {
            await file.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }

        var license = licenses.Verify(bytes);
        var today = Periods.PeriodEndpoints.Today(clock);
        if (license.IsExpired(today))
            throw new LicenseException("LICENSE_EXPIRED", $"這份授權已於 {license.ExpiresAt:yyyy-MM-dd} 到期，請續約後使用新的授權檔。");

        var before = LicenseStatusDto.From(licenses.GetState());
        await db.InWriteTransactionAsync(async () =>
        {
            // A licence smaller than what is already in use would lock people out; refuse it instead.
            var users = await db.Users.CountAsync(ct);
            var companies = await db.Companies.CountAsync(c => c.SandboxOf == null, ct);
            if (users > license.Seats || companies > license.Books)
                throw new LicenseException("LICENSE_TOO_SMALL",
                    $"這份授權可用 {license.Seats} 位使用者、{license.Books} 個公司帳套，目前已有 {users} 位使用者、{companies} 個帳套。請聯絡我們調整授權。");
            await audit.AppendAsync("license_activated", "license", license.LicenseId, before,
                new { license.LicenseId, license.Edition, license.Licensee, license.TaxId, license.Seats, license.Books, license.ExpiresAt, license.UpdatesUntil },
                userId: principal.UserId(), ct: ct);
            // Last step inside the transaction: if writing the file fails, the audit entry rolls back with it.
            licenses.Install(bytes);
            return 0;
        }, ct);

        // Every open window learns the new limits (status bar, dashboard).
        var state = licenses.GetState();
        foreach (var c in await db.Companies.AsNoTracking().ToListAsync(ct))
        {
            await using var book = await books.OpenAsync(c.Id, c.DbLocation, ct);
            await notifier.TrialUpdatedAsync(c.Id, TrialGuard.Status(state.Edition, await TrialCounter.CountAsync(book, ct)));
        }
        return Results.Ok(LicenseStatusDto.From(state));
    }
}
