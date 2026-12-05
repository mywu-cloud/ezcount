using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;

namespace LittleLedger.Api.Sidecar;

public sealed record SidecarReady(int Port, string Token);

public static class SidecarHosting
{
    /// <summary>
    /// Registers sidecar settings (section <c>Sidecar</c>). When started with <c>--sidecar</c>:
    /// listen on 127.0.0.1 with a random port, generate a one-time token, keep stdout for the
    /// ready line only (logs go to stderr) and watch stdin for shutdown.
    /// </summary>
    public static WebApplicationBuilder AddSidecar(this WebApplicationBuilder builder, string[] args)
    {
        var optionsBuilder = builder.Services.AddOptions<SidecarOptions>().BindConfiguration(SidecarOptions.Section);

        if (args.Contains(SidecarOptions.CommandLineFlag))
        {
            var token = NewToken();
            optionsBuilder.PostConfigure(o =>
            {
                o.Enabled = true;
                o.WatchStdin = true;
                o.Token = token;
            });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        }

        builder.Services.AddCors();
        builder.Services.AddHostedService<StdinWatcher>();
        return builder;
    }

    public static WebApplication UseSidecar(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<SidecarOptions>>().Value;
        if (!options.Enabled) return app;

        // CORS first so pre-flight requests (which carry no custom headers) are answered.
        app.UseCors(p => p
            .WithOrigins(options.AllowedOrigins)
            .AllowAnyMethod()
            .AllowAnyHeader()
            .WithExposedHeaders("ETag"));
        app.UseMiddleware<SidecarTokenMiddleware>();

        if (options.WatchStdin)
        {
            app.Lifetime.ApplicationStarted.Register(() =>
            {
                var port = ResolvePort(app);
                var json = JsonSerializer.Serialize(new SidecarReady(port, options.Token), JsonSerializerOptions.Web);
                Console.Out.WriteLine(SidecarOptions.ReadyPrefix + json);
                Console.Out.Flush();
            });
        }

        return app;
    }

    internal static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static int ResolvePort(WebApplication app)
    {
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses;
        var address = addresses?.FirstOrDefault() ?? throw new InvalidOperationException("API has no listening address.");
        return new Uri(address).Port;
    }
}
