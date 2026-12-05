namespace LittleLedger.Data;

public sealed class StorageOptions
{
    public const string Section = "Storage";

    /// <summary>Overrides the platform default data directory (tests, portable installs).</summary>
    public string? DataDirectory { get; set; }

    /// <summary>auto (DPAPI on Windows, Keychain on macOS, files elsewhere) | file | dpapi | keychain.</summary>
    public string? KeyStore { get; set; }

    /// <summary>
    /// Windows %APPDATA%\LittleLedger, macOS ~/Library/Application Support/LittleLedger
    /// (02-architecture.md), Linux $XDG_DATA_HOME/LittleLedger or ~/.local/share/LittleLedger.
    /// </summary>
    public string ResolveDataDirectory()
    {
        if (!string.IsNullOrWhiteSpace(DataDirectory)) return Path.GetFullPath(DataDirectory);
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LittleLedger");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "Application Support", "LittleLedger");
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return Path.Combine(string.IsNullOrEmpty(xdg) ? Path.Combine(home, ".local", "share") : xdg, "LittleLedger");
    }

    public string SystemDatabasePath => Path.Combine(ResolveDataDirectory(), "system.db");

    public string BackupDirectory(Guid companyId) => Path.Combine(ResolveDataDirectory(), "backups", companyId.ToString("N"));

    /// <summary>Scratch space for backup/restore; cleaned after each operation.</summary>
    public string TempDirectory => Path.Combine(ResolveDataDirectory(), "tmp");

    /// <summary>Location of a company's book file.</summary>
    public string CompanyBookPath(Guid companyId) =>
        Path.Combine(ResolveDataDirectory(), "books", $"{companyId:N}.llbook");
}
