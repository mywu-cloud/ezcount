using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace LittleLedger.Api.Sidecar;

/// <summary>Rejects any request that does not carry the sidecar's one-time token.</summary>
public sealed class SidecarTokenMiddleware(RequestDelegate next, IOptions<SidecarOptions> options)
{
    private readonly byte[] _expected = Encoding.UTF8.GetBytes(options.Value.Token);

    public async Task InvokeAsync(HttpContext context)
    {
        var supplied = context.Request.Headers[SidecarOptions.TokenHeader].ToString();
        // WebSocket upgrades from a browser cannot carry custom headers.
        if (supplied.Length == 0 && context.Request.Path.StartsWithSegments("/hubs"))
            supplied = context.Request.Query["sidecar_token"].ToString();
        if (_expected.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), _expected))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "UNAUTHENTICATED",
                    detail: "無法驗證連線來源。請關閉後重新開啟小帳房；若仍發生，請重新安裝程式。",
                    extensions: new Dictionary<string, object?> { ["code"] = "UNAUTHENTICATED" })
                .ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
