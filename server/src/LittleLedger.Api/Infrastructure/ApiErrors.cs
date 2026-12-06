using LittleLedger.Core.Licensing;
using LittleLedger.Core.Trial;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Infrastructure;

/// <summary>A request error with an RFC 9457 status, machine-readable code and a Chinese explanation.</summary>
public class ApiException(int status, string code, string title, string detail, IDictionary<string, object?>? extensions = null)
    : Exception(detail)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public string Title { get; } = title;
    public IDictionary<string, object?> Extensions { get; } = extensions ?? new Dictionary<string, object?>();
}

public sealed class ValidationFailedException(IDictionary<string, string[]> errors)
    : ApiException(StatusCodes.Status400BadRequest, "VALIDATION_FAILED", "資料格式有誤", "請依欄位提示修正後再送出。")
{
    public IDictionary<string, string[]> Errors { get; } = errors;
}

public static class ApiErrors
{
    public const string ProblemTypeBase = "https://littleledger.tw/problems/";

    public static ApiException NotFound(string what) =>
        new(StatusCodes.Status404NotFound, "NOT_FOUND", $"找不到{what}", $"找不到指定的{what}，可能已被刪除。請重新整理清單後再試。");

    public static ApiException VersionConflict() =>
        new(StatusCodes.Status409Conflict, "VERSION_CONFLICT", "資料已被其他人修改",
            "這筆資料在您開啟後已被修改。請重新載入，確認最新內容後再存檔。");

    public static ApiException IfMatchRequired() =>
        new(StatusCodes.Status428PreconditionRequired, "IF_MATCH_REQUIRED", "缺少版本資訊",
            "修改資料時必須附上 If-Match 版本標頭。請重新載入資料後再存檔。");

    public static ApiException InvalidCredentials() =>
        new(StatusCodes.Status401Unauthorized, "INVALID_CREDENTIALS", "帳號或密碼錯誤",
            "請確認帳號與密碼（密碼區分大小寫）後再試。連續輸入錯誤 5 次，帳號會鎖定 15 分鐘。");

    public static ApiException AccountLocked(DateTimeOffset lockedUntil, DateTimeOffset now)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling((lockedUntil - now).TotalMinutes));
        return new(StatusCodes.Status423Locked, "ACCOUNT_LOCKED", "帳號已暫時鎖定",
            $"因連續輸入錯誤，帳號已鎖定。請於 {minutes} 分鐘後再試。",
            new Dictionary<string, object?> { ["lockedUntil"] = lockedUntil });
    }

    public static ApiException AccountDisabled() =>
        new(StatusCodes.Status403Forbidden, "ACCOUNT_DISABLED", "帳號已停用", "這個帳號已被停用，請洽系統管理員。");

    public static ApiException AccountExpired() =>
        new(StatusCodes.Status403Forbidden, "ACCOUNT_EXPIRED", "帳號已到期", "這個帳號的使用期限已過，請洽系統管理員延長。");

    public static ApiException InvalidTotp() =>
        new(StatusCodes.Status401Unauthorized, "INVALID_TOTP", "驗證碼錯誤",
            "請輸入驗證器 App 目前顯示的 6 位數字；若一直錯誤，請確認手機時間是否正確。");

    public static ApiException TotpChallengeExpired() =>
        new(StatusCodes.Status401Unauthorized, "TOTP_CHALLENGE_EXPIRED", "驗證已逾時", "請重新輸入帳號與密碼。");

    public static ApiException Unauthenticated() =>
        new(StatusCodes.Status401Unauthorized, "UNAUTHENTICATED", "尚未登入或登入已逾時", "請重新登入後再試。");

    public static ApiException SetupCompleted() =>
        new(StatusCodes.Status409Conflict, "SETUP_COMPLETED", "系統管理員已建立",
            "系統已經有使用者，不能再以啟用精靈建立管理員。請登入後由系統管理員新增使用者。");

    /// <summary>Maps exceptions to application/problem+json responses.</summary>
    public static async Task HandleAsync(HttpContext context)
    {
        var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
        var (status, code, title, detail, extensions) = error switch
        {
            ValidationFailedException v => (v.Status, v.Code, v.Title, v.Message,
                new Dictionary<string, object?> { ["errors"] = v.Errors }),
            ApiException a => (a.Status, a.Code, a.Title, a.Message, a.Extensions),
            BadHttpRequestException b => (StatusCodes.Status400BadRequest, "VALIDATION_FAILED", "資料格式有誤",
                b.InnerException is System.Text.Json.JsonException j && j.Message.Length > 0 && !j.Message.StartsWith("The JSON", StringComparison.Ordinal)
                    ? j.Message
                    : "送出的資料格式不正確，請檢查欄位內容後再試。",
                null),
            Data.CompanyDb.BookKeyMissingException => (StatusCodes.Status409Conflict, "BOOK_KEY_MISSING", "找不到帳套金鑰",
                "這個帳套是加密的，但這台電腦上找不到它的金鑰（例如資料夾是從別台電腦複製過來的）。請在原電腦操作，或用備份檔還原。", null),
            Core.Accounting.AccountingRuleException r => (
                r.Kind == Core.Accounting.RuleViolationKind.Conflict ? StatusCodes.Status409Conflict : StatusCodes.Status422UnprocessableEntity,
                r.Code, r.Title, r.Message, null),
            LicenseException l => (StatusCodes.Status422UnprocessableEntity, l.Code, l.Code switch
            {
                "LICENSE_EXPIRED" => "授權已到期",
                "LICENSE_TOO_SMALL" => "授權的人數或帳套數不足",
                "LICENSE_UNTRUSTED" => "授權檔不受信任",
                "LICENSE_SIGNATURE_INVALID" => "授權檔簽章不符",
                _ => "授權檔無法使用",
            }, l.Message, null),
            LicenseLimitException l => (StatusCodes.Status402PaymentRequired, l.Code, l.Title, l.Message, null),
            TrialLimitExceededException t => (StatusCodes.Status402PaymentRequired, t.Code, t.Title, t.Message,
                new Dictionary<string, object?> { ["used"] = t.Used, ["limit"] = t.Limit }),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "VERSION_CONFLICT", "資料已被其他人修改",
                "這筆資料在您開啟後已被修改。請重新載入，確認最新內容後再存檔。", null),
            _ => (StatusCodes.Status500InternalServerError, "INTERNAL_ERROR", "系統發生錯誤",
                "系統發生未預期的錯誤，資料沒有變更。請稍後再試；若持續發生，請匯出診斷資訊並聯絡客服。", null),
        };

        var all = new Dictionary<string, object?>(extensions ?? new Dictionary<string, object?>()) { ["code"] = code };
        var type = error is TrialLimitExceededException
            ? ProblemTypeBase + "trial-limit"
            : ProblemTypeBase + code.ToLowerInvariant().Replace('_', '-');
        context.Response.StatusCode = status;
        await Results.Problem(statusCode: status, title: title, detail: detail, type: type, extensions: all)
            .ExecuteAsync(context);
    }
}
