using LittleLedger.Core;

namespace LittleLedger.Api;

public sealed record HealthResponse(string Status, string Product, string Version);

public static class HealthEndpoints
{
    public const string Path = "/api/v1/health";

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, () => Results.Ok(new HealthResponse("ok", ProductInfo.Name, ProductInfo.Version)))
           .WithName("GetHealth")
           .AllowAnonymous();
        return app;
    }
}
