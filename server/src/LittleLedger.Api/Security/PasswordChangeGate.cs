using LittleLedger.Api.Infrastructure;

namespace LittleLedger.Api.Security;

/// <summary>Marks endpoints a user may call before changing a temporary password.</summary>
public sealed class AllowDuringPasswordChangeAttribute : Attribute;

/// <summary>
/// First login with a temporary password: everything except changing the password and
/// logging out returns 403 PASSWORD_CHANGE_REQUIRED.
/// </summary>
public sealed class PasswordChangeGate(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.HasClaim(AuthClaims.MustChangePassword, "true") &&
            context.GetEndpoint()?.Metadata.GetMetadata<AllowDuringPasswordChangeAttribute>() is null)
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "PASSWORD_CHANGE_REQUIRED", "請先變更密碼",
                "這是第一次登入或密碼已被重設，請先設定新密碼才能繼續使用。");
        }
        await next(context);
    }
}
