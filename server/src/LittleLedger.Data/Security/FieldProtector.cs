using System.Security.Cryptography;
using System.Text;

namespace LittleLedger.Data.Security;

/// <summary>
/// Field-level encryption for sensitive columns (TOTP secrets now; ID numbers and bank
/// accounts later): AES-256-GCM, stored as "v1:" + base64(nonce | ciphertext | tag).
/// The key is kept in the key store as "field"; a key file left by earlier versions
/// (keys/field.key) is moved into the store on first use.
/// </summary>
public sealed class FieldProtector
{
    private const string Prefix = "v1:";
    private const string KeyName = "field";
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private readonly byte[] _key;

    public FieldProtector(IKeyStore keys, StorageOptions storage)
    {
        var key = keys.Get(KeyName);
        if (key is null)
        {
            // Keys created before the key store existed lived in a plain file.
            var legacy = Path.Combine(storage.ResolveDataDirectory(), "keys", "field.key");
            key = File.Exists(legacy) ? File.ReadAllBytes(legacy) : RandomNumberGenerator.GetBytes(32);
            keys.Set(KeyName, key);
            if (File.Exists(legacy) && keys.GetType() != typeof(FileKeyStore)) File.Delete(legacy);
        }
        if (key.Length != 32) throw new InvalidOperationException("Field encryption key is corrupt.");
        _key = key;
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
