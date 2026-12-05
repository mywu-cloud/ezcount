namespace LittleLedger.Api.Sidecar;

/// <summary>
/// Single-machine mode: the API runs as a Tauri sidecar, listens only on 127.0.0.1
/// and every request must carry the one-time token handed to the desktop client.
/// </summary>
public sealed class SidecarOptions
{
    public const string Section = "Sidecar";

    /// <summary>Command-line switch that turns sidecar mode on.</summary>
    public const string CommandLineFlag = "--sidecar";

    /// <summary>Header that carries the one-time token on every request.</summary>
    public const string TokenHeader = "X-LittleLedger-Token";

    /// <summary>Line prefix written to stdout once the API is listening.</summary>
    public const string ReadyPrefix = "LITTLELEDGER_READY ";

    /// <summary>Command the desktop client writes to stdin to request a graceful shutdown.</summary>
    public const string ShutdownCommand = "shutdown";

    public bool Enabled { get; set; }

    public string Token { get; set; } = "";

    /// <summary>Stop the API when stdin closes or receives <see cref="ShutdownCommand"/>.</summary>
    public bool WatchStdin { get; set; }

    /// <summary>Webview origins allowed to call the API (Tauri on Windows, macOS/Linux, and Vite dev server).</summary>
    public string[] AllowedOrigins { get; set; } =
    [
        "http://tauri.localhost",
        "https://tauri.localhost",
        "tauri://localhost",
        "http://localhost:1420",
    ];
}
