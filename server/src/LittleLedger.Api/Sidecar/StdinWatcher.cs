using Microsoft.Extensions.Options;

namespace LittleLedger.Api.Sidecar;

/// <summary>
/// Stops the API when the desktop client asks for it (writes "shutdown" to stdin) or
/// disappears (stdin reaches end of file). Stopping goes through the normal host
/// shutdown so pending writes finish first.
/// </summary>
public sealed class StdinWatcher(
    IHostApplicationLifetime lifetime,
    IOptions<SidecarOptions> options,
    ILogger<StdinWatcher> logger) : BackgroundService
{
    private readonly TextReader _input = Console.In;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.WatchStdin) return;

        // Console.In.ReadLine blocks and ignores cancellation, so read on a pool thread and
        // race it against host shutdown.
        var reader = Task.Run(ReadUntilShutdownRequest, CancellationToken.None);
        var stopping = Task.Delay(Timeout.Infinite, stoppingToken);
        if (await Task.WhenAny(reader, stopping) == reader)
        {
            lifetime.StopApplication();
        }
    }

    private void ReadUntilShutdownRequest()
    {
        while (true)
        {
            var line = _input.ReadLine();
            if (line is null)
            {
                logger.LogInformation("stdin closed; stopping");
                return;
            }
            if (string.Equals(line.Trim(), SidecarOptions.ShutdownCommand, StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation("shutdown requested by desktop client");
                return;
            }
        }
    }
}
