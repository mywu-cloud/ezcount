using System.Security.Claims;

namespace LittleLedger.Api.Security;

public static class AuthClaims
{
    public const string SessionId = "sid";
    public const string MustChangePassword = "must_change_password";
}

public static class CurrentUserExtensions
{
    public static Guid? UserId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public static Guid RequiredUserId(this ClaimsPrincipal user) =>
        user.UserId() ?? throw new InvalidOperationException("Endpoint requires an authenticated user.");

    public static Guid? SessionId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(AuthClaims.SessionId), out var id) ? id : null;

    /// <summary>Computer name sent by the desktop client; falls back to the API host's name.</summary>
    public static string DeviceName(this HttpContext context)
    {
        var header = context.Request.Headers["X-LittleLedger-Device"].ToString().Trim();
        if (header.Length == 0) return Environment.MachineName;
        return header.Length <= 100 ? header : header[..100];
    }
}
