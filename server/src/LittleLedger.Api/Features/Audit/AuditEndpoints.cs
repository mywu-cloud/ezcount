using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Audit;
using LittleLedger.Core.Domain;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Audit;

public sealed record AuditEntryDto(
    long Id,
    DateTimeOffset At,
    Guid? CompanyId,
    Guid? UserId,
    string? Username,
    string Device,
    string Action,
    string Entity,
    string? EntityId,
    JsonElement? Before,
    JsonElement? After);

public sealed record AuditPage(IReadOnlyList<AuditEntryDto> Items, long? NextBeforeId);

public sealed record AuditVerifyResult(bool Valid, long Checked, long? BrokenAtId, string? Reason, DateTimeOffset? BrokenAt, string Message);

/// <summary>Audit log query and hash-chain verification (system.view).</summary>
public static class AuditEndpoints
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 500;
    private const int VerifyBatch = 1000;

    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/audit-log").WithTags("Audit");
        group.MapGet("/", QueryAsync).RequirePermission(Modules.System, PermissionAction.View, PermissionScope.AnyCompany);
        group.MapGet("/verify", VerifyAsync).RequirePermission(Modules.System, PermissionAction.View, PermissionScope.AnyCompany);
        return app;
    }

    /// <summary>
    /// Newest first. Filters: entity, action (comma-separated), user (id), from/to (dates, inclusive, ISO 8601), entityId.
    /// Page with beforeId = previous page's nextBeforeId. Entries of companies where the caller
    /// lacks system.view are hidden; system-wide entries (no company) are shown.
    /// </summary>
    private static async Task<IResult> QueryAsync(
        ClaimsPrincipal principal, SystemDbContext db, HttpRequest request, CancellationToken ct,
        string? entity = null, string? action = null, Guid? user = null, string? entityId = null, string? from = null, string? to = null,
        long? beforeId = null, int? limit = null)
    {
        var v = new Validator();
        var fromDate = ParseDate(from, "from", v);
        var toDate = ParseDate(to, "to", v);
        v.Check(limit is null or >= 1 and <= MaxLimit, "limit", $"每頁筆數需介於 1 到 {MaxLimit}。");
        v.Check(fromDate is null || toDate is null || fromDate <= toDate, "to", "結束日期不可早於開始日期。");
        v.ThrowIfInvalid();

        var userId = principal.RequiredUserId();
        var visibleCompanies = db.UserCompanyRoles
            .Where(r => r.UserId == userId)
            .Where(r => db.RolePermissions.Any(p => p.RoleId == r.RoleId && p.Module == Modules.System && p.Action == PermissionAction.View))
            .Select(r => r.CompanyId);

        var query = db.AuditLog.AsNoTracking()
            .Where(a => a.CompanyId == null || visibleCompanies.Contains(a.CompanyId.Value));
        if (!string.IsNullOrWhiteSpace(entity)) query = query.Where(a => a.Entity == entity);
        if (!string.IsNullOrWhiteSpace(action))
        {
            // Comma-separated, e.g. login,login_failed,logout,account_locked for 登入紀錄.
            var actions = action.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            query = query.Where(a => actions.Contains(a.Action));
        }
        if (!string.IsNullOrWhiteSpace(entityId)) query = query.Where(a => a.EntityId == entityId);
        if (user is not null) query = query.Where(a => a.UserId == user);
        // Dates are calendar days in local (Taiwan) time; `at` is stored in UTC.
        if (fromDate is not null)
        {
            var start = LocalDayStartUtc(fromDate.Value);
            query = query.Where(a => a.At >= start);
        }
        if (toDate is not null)
        {
            var end = LocalDayStartUtc(toDate.Value.AddDays(1));
            query = query.Where(a => a.At < end);
        }
        if (beforeId is not null) query = query.Where(a => a.Id < beforeId);

        var take = limit ?? DefaultLimit;
        var rows = await query.OrderByDescending(a => a.Id).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var userIds = page.Where(a => a.UserId != null).Select(a => a.UserId!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Username, ct);

        var items = page.Select(a => new AuditEntryDto(
            a.Id, a.At, a.CompanyId, a.UserId, a.UserId is { } uid && names.TryGetValue(uid, out var n) ? n : null,
            a.Device, a.Action, a.Entity, a.EntityId, Json(a.Before), Json(a.After))).ToList();
        return Results.Ok(new AuditPage(items, rows.Count > take ? page[^1].Id : null));
    }

    /// <summary>Re-computes every hash from the first entry and reports where the chain first breaks.</summary>
    private static async Task<IResult> VerifyAsync(SystemDbContext db, CancellationToken ct)
    {
        var verifier = new AuditChainVerifier();
        DateTimeOffset? brokenAt = null;
        long after = 0;
        var done = false;
        while (!done)
        {
            var batch = await db.AuditLog.AsNoTracking().Where(a => a.Id > after).OrderBy(a => a.Id).Take(VerifyBatch).ToListAsync(ct);
            if (batch.Count == 0) break;
            foreach (var a in batch)
            {
                var stored = new StoredAuditEntry(a.Id,
                    new AuditRecord(a.CompanyId, a.UserId, a.At, a.Device, a.Action, a.Entity, a.EntityId, a.Before, a.After),
                    a.PrevHash, a.Hash);
                if (!verifier.Add(stored))
                {
                    brokenAt = a.At;
                    done = true;
                    break;
                }
            }
            after = batch[^1].Id;
        }

        var r = verifier.Result;
        var message = r.Valid
            ? $"稽核日誌完整，共驗證 {r.Checked} 筆，沒有發現竄改。"
            : r.Reason switch
            {
                AuditBreak.HashMismatch => $"第 {r.BrokenAtId} 筆的內容與雜湊不符，這筆紀錄可能被修改過；之後的紀錄無法確認。",
                AuditBreak.PrevHashMismatch => $"第 {r.BrokenAtId} 筆與前一筆的雜湊鏈不相連，前面的紀錄可能被修改、刪除或插入；之後的紀錄無法確認。",
                _ => $"第 {r.LastId} 筆之後到第 {r.BrokenAtId} 筆之間有紀錄被刪除；之後的紀錄無法確認。",
            } + "請保留目前的資料庫檔案，並由備份比對異動。";
        return Results.Ok(new AuditVerifyResult(r.Valid, r.Checked, r.BrokenAtId,
            r.Reason is null ? null : SnakeCase.Of(r.Reason.Value), brokenAt, message));
    }

    private static readonly TimeZoneInfo Taipei = ResolveTaipei();

    private static TimeZoneInfo ResolveTaipei()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"); }
    }

    private static DateTimeOffset LocalDayStartUtc(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), Taipei.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();

    private static DateOnly? ParseDate(string? value, string field, Validator v)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        v.Add(field, "日期請用 YYYY-MM-DD 格式，例如 2026-12-05。");
        return null;
    }

    private static JsonElement? Json(string? raw) => raw is null ? null : JsonDocument.Parse(raw).RootElement.Clone();
}
