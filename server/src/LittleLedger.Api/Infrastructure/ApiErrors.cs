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
