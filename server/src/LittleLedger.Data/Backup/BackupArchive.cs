using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LittleLedger.Core.Backup;
using LittleLedger.Core.Serialization;

namespace LittleLedger.Data.Backup;

/// <summary>Key derived from the company's backup password (PBKDF2-SHA256).</summary>
public sealed record BackupKey(string KeyId, byte[] Key, byte[] Salt, int Iterations)
{
    public const int DefaultIterations = 600_000;

    public static BackupKey FromPassword(string password, byte[]? salt = null, int iterations = DefaultIterations)
    {
        salt ??= RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        return new BackupKey(IdOf(salt), key, salt, iterations);
    }

    public static string IdOf(byte[] salt) => Convert.ToHexStringLower(SHA256.HashData(salt))[..16];

    /// <summary>Serialized form kept in the key store.</summary>
    public byte[] ToStored() => JsonSerializer.SerializeToUtf8Bytes(new Stored(Convert.ToBase64String(Salt), Iterations, Convert.ToBase64String(Key)));

    public static BackupKey FromStored(byte[] stored)
    {
        var s = JsonSerializer.Deserialize<Stored>(stored)!;
        var salt = Convert.FromBase64String(s.Salt);
        return new BackupKey(IdOf(salt), Convert.FromBase64String(s.Key), salt, s.Iterations);
    }

    private sealed record Stored(string Salt, int Iterations, string Key);
}

/// <summary>Plaintext but authenticated header of a backup file.</summary>
public sealed record BackupHeader(
    int Format,
    string Kdf,
    string Salt,
    int Iterations,
    string KeyId,
    Guid CompanyId,
    DateTimeOffset CreatedAt,
    BackupKind Kind,
    string AppVersion,
    string SchemaVersion,
    int ChunkSize,
    string Nonce);

public sealed class BackupFormatException(string message) : Exception(message);

/// <summary>
/// Backup file (.llbak): "LLBAK" 0x01 | uint32 header length | header JSON | chunks.
/// The book is gzip-compressed, then encrypted in 1 MiB chunks with AES-256-GCM; each
/// chunk's associated data binds the header hash, the chunk index and a last-chunk flag,
/// so reordering, truncation or header edits are detected. Contains a plaintext copy of the
/// book once decrypted, so it is only ever written/read through temp files that are deleted.
/// </summary>
public static class BackupArchive
{
    private static readonly byte[] Magic = [(byte)'L', (byte)'L', (byte)'B', (byte)'A', (byte)'K', 1];
    private const int ChunkSize = 1 << 20;
    private const int TagBytes = 16;

    public static void Write(string plaintextBookPath, string archivePath, BackupKey key, Guid companyId,
        DateTimeOffset createdAt, BackupKind kind, string appVersion, string schemaVersion)
    {
        var header = new BackupHeader(1, "pbkdf2-sha256", Convert.ToBase64String(key.Salt), key.Iterations, key.KeyId,
            companyId, createdAt, kind, appVersion, schemaVersion, ChunkSize, Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)));
        var headerBytes = JsonSerializer.SerializeToUtf8Bytes(header, LedgerJson.Storage);
        var headerHash = SHA256.HashData(headerBytes);

        var compressed = archivePath + ".gz.tmp";
        try
        {
            using (var source = File.OpenRead(plaintextBookPath))
            using (var gz = new GZipStream(File.Create(compressed), CompressionLevel.Optimal))
                source.CopyTo(gz);

            using var input = File.OpenRead(compressed);
            using var output = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write);
            output.Write(Magic);
            Span<byte> len = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(len, (uint)headerBytes.Length);
            output.Write(len);
            output.Write(headerBytes);

            using var aes = new AesGcm(key.Key, TagBytes);
            var baseNonce = Convert.FromBase64String(header.Nonce);
            var buffer = new byte[ChunkSize];
            var next = new byte[ChunkSize];
            var read = input.ReadAtLeast(buffer, ChunkSize, throwOnEndOfStream: false);
            for (long index = 0; ; index++)
            {
                var nextRead = read == ChunkSize ? input.ReadAtLeast(next, ChunkSize, throwOnEndOfStream: false) : 0;
                var isLast = nextRead == 0;
                var cipher = new byte[read + TagBytes];
                aes.Encrypt(NonceFor(baseNonce, index), buffer.AsSpan(0, read), cipher.AsSpan(0, read), cipher.AsSpan(read), Aad(headerHash, index, isLast));
                BinaryPrimitives.WriteUInt32LittleEndian(len, (uint)cipher.Length);
                output.Write(len);
                output.Write(cipher);
                if (isLast) break;
                (buffer, next) = (next, buffer);
                read = nextRead;
            }
            output.Flush(flushToDisk: true);
        }
        finally
        {
            if (File.Exists(compressed)) File.Delete(compressed);
        }
    }

    public static BackupHeader ReadHeader(string archivePath)
    {
        using var input = File.OpenRead(archivePath);
        return ReadHeader(input, out _);
    }

    /// <summary>Decrypts and decompresses into <paramref name="plaintextBookPath"/>; throws if the key is wrong or the file was altered.</summary>
    public static BackupHeader Extract(string archivePath, BackupKey key, string plaintextBookPath)
    {
        var compressed = plaintextBookPath + ".gz.tmp";
        try
        {
            BackupHeader header;
            using (var input = File.OpenRead(archivePath))
            using (var output = File.Create(compressed))
            {
                header = ReadHeader(input, out var headerBytes);
                if (header.KeyId != key.KeyId) throw new BackupFormatException("This backup was made with a different backup password.");
                var headerHash = SHA256.HashData(headerBytes);
                var baseNonce = Convert.FromBase64String(header.Nonce);
                using var aes = new AesGcm(key.Key, TagBytes);
                Span<byte> len = stackalloc byte[4];
                for (long index = 0; ; index++)
                {
                    if (input.ReadAtLeast(len, 4, throwOnEndOfStream: false) < 4) throw new BackupFormatException("Backup file is truncated.");
                    var cipherLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(len);
                    if (cipherLength < TagBytes || cipherLength > header.ChunkSize + TagBytes) throw new BackupFormatException("Backup file is corrupt.");
                    var cipher = new byte[cipherLength];
                    input.ReadExactly(cipher);
                    var plain = new byte[cipherLength - TagBytes];
                    var isLast = input.Position == input.Length;
                    try
                    {
                        aes.Decrypt(NonceFor(baseNonce, index), cipher.AsSpan(0, plain.Length), cipher.AsSpan(plain.Length), plain, Aad(headerHash, index, isLast));
                    }
                    catch (AuthenticationTagMismatchException)
                    {
                        throw new BackupFormatException("Backup file was altered, truncated or the password is wrong.");
                    }
                    output.Write(plain);
                    if (isLast) break;
                }
            }
            using (var gz = new GZipStream(File.OpenRead(compressed), CompressionMode.Decompress))
            using (var book = File.Create(plaintextBookPath))
                gz.CopyTo(book);
            return header;
        }
        finally
        {
            if (File.Exists(compressed)) File.Delete(compressed);
        }
    }

    private static BackupHeader ReadHeader(Stream input, out byte[] headerBytes)
    {
        Span<byte> magic = stackalloc byte[6];
        if (input.ReadAtLeast(magic, 6, throwOnEndOfStream: false) < 6 || !magic.SequenceEqual(Magic))
            throw new BackupFormatException("Not a LittleLedger backup file.");
        Span<byte> len = stackalloc byte[4];
        input.ReadExactly(len);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(len);
        if (length > 64 * 1024) throw new BackupFormatException("Backup header is corrupt.");
        headerBytes = new byte[length];
        input.ReadExactly(headerBytes);
        return JsonSerializer.Deserialize<BackupHeader>(headerBytes, LedgerJson.Storage) ?? throw new BackupFormatException("Backup header is empty.");
    }

    private static byte[] NonceFor(byte[] baseNonce, long index)
    {
        var nonce = (byte[])baseNonce.Clone();
        var counter = BinaryPrimitives.ReadUInt64BigEndian(nonce.AsSpan(4)) ^ (ulong)index;
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), counter);
        return nonce;
    }

    private static byte[] Aad(byte[] headerHash, long index, bool isLast)
    {
        var aad = new byte[headerHash.Length + 9];
        headerHash.CopyTo(aad, 0);
        BinaryPrimitives.WriteInt64BigEndian(aad.AsSpan(headerHash.Length), index);
        aad[^1] = isLast ? (byte)1 : (byte)0;
        return aad;
    }
}
