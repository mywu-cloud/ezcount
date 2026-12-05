using System.Security.Claims;
using System.Text.Encodings.Web;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Core.Domain;
using LittleLedger.Data.SystemDb;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LittleLedger.Api.Security;

/// <summary>
/// Validates opaque access tokens against auth_sessions on every request and re-reads the
/// user, so disabling an account or logging out takes effect immediately.
/// </summary>
public sealed class BearerAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    SystemDbContext db,
    TimeProvider clock) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Bearer";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        string token;
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) token = header["Bearer ".Length..].Trim();
        else if (Request.Path.StartsWithSegments("/hubs") && Request.Query["access_token"].ToString() is { Length: > 0 } q) token = q;
        else return AuthenticateResult.NoResult();
        if (!token.StartsWith(AuthTokens.AccessPrefix, StringComparison.Ordinal)) return AuthenticateResult.Fail("not an access token");

        var hash = AuthTokens.Hash(token);
        var session = await db.AuthSessions.AsNoTracking().FirstOrDefaultAsync(s => s.AccessTokenHash == hash, Context.RequestAborted);
        var now = clock.GetUtcNow();
        if (session is null || session.RevokedAt is not null || session.AccessExpiresAt <= now)
            return AuthenticateResult.Fail("invalid or expired token");

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == session.UserId, Context.RequestAborted);
        if (user is null || !AccountState.CanSignIn(user, clock)) return AuthenticateResult.Fail("account not active");

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(AuthClaims.SessionId, session.Id.ToString()),
        };
        if (user.MustChangePassword) claims.Add(new Claim(AuthClaims.MustChangePassword, "true"));
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) =>
        Write(StatusCodes.Status401Unauthorized, "UNAUTHENTICATED", "尚未登入或登入已逾時", "請重新登入後再試。");

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        Write(StatusCodes.Status403Forbidden, "FORBIDDEN", "沒有權限", "您的角色不允許這項操作。如需權限，請洽系統管理員。");

    private Task Write(int status, string code, string title, string detail)
    {
        Response.StatusCode = status;
        return Results.Problem(statusCode: status, title: title, detail: detail,
                type: ApiErrors.ProblemTypeBase + code.ToLowerInvariant(),
                extensions: new Dictionary<string, object?> { ["code"] = code })
            .ExecuteAsync(Context);
    }
}

public static class AccountState
{
    /// <summary>Active and not past its expiry date (external auditors may have one).</summary>
    public static bool CanSignIn(User user, TimeProvider clock) =>
        user.Status == UserStatus.Active &&
        (user.ExpiresAt is null || user.ExpiresAt >= DateOnly.FromDateTime(clock.GetLocalNow().DateTime));
}
