using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace LittleLedger.Data.Security;

/// <summary>
/// Keeps secret keys outside the database files: book encryption keys, the field-encryption
/// key and backup keys. Windows protects them with DPAPI (current user), macOS stores them in
/// the login Keychain, other platforms (and tests) use files readable only by the owner.
/// </summary>
public interface IKeyStore
{
    byte[]? Get(string name);
    void Set(string name, byte[] value);
    void Delete(string name);
}

public static class KeyStores
{
    /// <summary>Storage:KeyStore = auto (default) | file | dpapi | keychain.</summary>
    public static IKeyStore Create(StorageOptions storage)
    {
        var dir = Path.Combine(storage.ResolveDataDirectory(), "keys");
        var mode = (storage.KeyStore ?? "auto").ToLowerInvariant();
        return mode switch
        {
            "file" => new FileKeyStore(dir),
            "dpapi" when OperatingSystem.IsWindows() => new DpapiKeyStore(dir),
            "keychain" when OperatingSystem.IsMacOS() => new MacKeychainKeyStore(storage.ResolveDataDirectory()),
            "auto" when OperatingSystem.IsWindows() => new DpapiKeyStore(dir),
            "auto" when OperatingSystem.IsMacOS() => new MacKeychainKeyStore(storage.ResolveDataDirectory()),
            "auto" => new FileKeyStore(dir),
            _ => throw new InvalidOperationException($"Key store '{mode}' is not available on this platform."),
        };
    }

    /// <summary>Key names become file names / keychain accounts: keep them to [a-z0-9-].</summary>
    internal static string SafeName(string name)
    {
        if (name.Length == 0 || !name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
            throw new ArgumentException($"Invalid key name '{name}'.", nameof(name));
        return name;
    }
}

/// <summary>One file per key, mode 600. Used on Linux and in tests.</summary>
public class FileKeyStore(string directory) : IKeyStore
{
    protected virtual string Extension => ".key";

    protected string PathOf(string name) => Path.Combine(directory, KeyStores.SafeName(name) + Extension);

    public byte[]? Get(string name)
    {
        var path = PathOf(name);
        return File.Exists(path) ? Unwrap(File.ReadAllBytes(path)) : null;
    }

    public void Set(string name, byte[] value)
    {
        Directory.CreateDirectory(directory);
        var path = PathOf(name);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            stream.Write(Wrap(value));
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    public void Delete(string name)
    {
        var path = PathOf(name);
        if (File.Exists(path)) File.Delete(path);
    }

    protected virtual byte[] Wrap(byte[] value) => value;
    protected virtual byte[] Unwrap(byte[] stored) => stored;
}

/// <summary>Files encrypted with Windows DPAPI for the current user: useless on another account or machine.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiKeyStore(string directory) : FileKeyStore(directory)
{
    private static readonly byte[] Entropy = "LittleLedger key store v1"u8.ToArray();

    protected override string Extension => ".dpapi";

    protected override byte[] Wrap(byte[] value) => ProtectedData.Protect(value, Entropy, DataProtectionScope.CurrentUser);
    protected override byte[] Unwrap(byte[] stored) => ProtectedData.Unprotect(stored, Entropy, DataProtectionScope.CurrentUser);
}

/// <summary>
/// macOS login Keychain via /usr/bin/security (generic passwords, service "tw.littleledger").
/// The account name includes a hash of the data directory so separate installs do not collide.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacKeychainKeyStore(string dataDirectory) : IKeyStore
{
    private const string Service = "tw.littleledger";
    private readonly string _prefix = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataDirectory))))[..12];

    private string Account(string name) => $"{_prefix}-{KeyStores.SafeName(name)}";

    public byte[]? Get(string name)
    {
        var (code, output) = Run("find-generic-password", "-s", Service, "-a", Account(name), "-w");
        if (code == 44) return null; // errSecItemNotFound
        if (code != 0) throw new InvalidOperationException($"Keychain read failed ({code}).");
        return Convert.FromHexString(output.Trim());
    }

    public void Set(string name, byte[] value)
    {
        var (code, _) = Run("add-generic-password", "-U", "-s", Service, "-a", Account(name), "-w", Convert.ToHexStringLower(value));
        if (code != 0) throw new InvalidOperationException($"Keychain write failed ({code}).");
    }

    public void Delete(string name)
    {
        var (code, _) = Run("delete-generic-password", "-s", Service, "-a", Account(name));
        if (code is not (0 or 44)) throw new InvalidOperationException($"Keychain delete failed ({code}).");
    }

    private static (int Code, string Output) Run(params string[] args)
    {
        var psi = new ProcessStartInfo("/usr/bin/security") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        if (!p.WaitForExit(15_000))
        {
            p.Kill();
            throw new TimeoutException("Keychain did not respond.");
        }
        return (p.ExitCode, output);
    }
}
