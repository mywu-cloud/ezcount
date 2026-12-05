using System.Security.Cryptography;
using System.Text;

namespace LittleLedger.Data.Security;

/// <summary>
/// Field-level encryption for sensitive columns (TOTP secrets now; ID numbers and bank
/// accounts later): AES-256-GCM, stored as "v1:" + base64(nonce | ciphertext | tag).
/// The key lives in &lt;data&gt;/keys/field.key and is created on first use.
/// </summary>
public sealed class FieldProtector
{
    private const string Prefix = "v1:";
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private readonly byte[] _key;

    public FieldProtector(StorageOptions storage)
    {
        var dir = Path.Combine(storage.ResolveDataDirectory(), "keys");
        var path = Path.Combine(dir, "field.key");
        Directory.CreateDirectory(dir);
        if (!File.Exists(path))
        {
            var key = RandomNumberGenerator.GetBytes(32);
            try
            {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(key);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another process created it first; use theirs.
            }
        }
        _key = File.ReadAllBytes(path);
        if (_key.Length != 32) throw new InvalidOperationException($"Field key {path} is corrupt.");
    }

    public string Protect(byte[] plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var output = new byte[NonceBytes + plaintext.Length + TagBytes];
        using var aes = new AesGcm(_key, TagBytes);
        aes.Encrypt(nonce, plaintext,
            output.AsSpan(NonceBytes, plaintext.Length),
            output.AsSpan(NonceBytes + plaintext.Length, TagBytes));
        nonce.CopyTo(output, 0);
        return Prefix + Convert.ToBase64String(output);
    }

    public byte[] Unprotect(string protectedValue)
    {
        if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
            throw new CryptographicException("Unknown protected value format.");
        var data = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        var length = data.Length - NonceBytes - TagBytes;
        var plaintext = new byte[length];
        using var aes = new AesGcm(_key, TagBytes);
        aes.Decrypt(data.AsSpan(0, NonceBytes), data.AsSpan(NonceBytes, length), data.AsSpan(NonceBytes + length), plaintext);
        return plaintext;
    }

    public string Protect(string text) => Protect(Encoding.UTF8.GetBytes(text));
}
