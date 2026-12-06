using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace LittleLedger.Data.CompanyDb;

/// <summary>
/// Low-level operations on book files with SQLCipher: open with a key, convert between
/// encrypted and plaintext copies (sqlcipher_export), check what a file is.
/// </summary>
public static class BookFiles
{
    private static readonly byte[] PlainHeader = "SQLite format 3\0"u8.ToArray();

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    /// <summary>Connection string for an encrypted book; the hex key is the SQLCipher passphrase.</summary>
    public static string ConnectionString(string path, byte[]? key) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = SqliteOpenMode.ReadWriteCreate,
        ForeignKeys = true,
        DefaultTimeout = 30,
        Password = key is null ? null : Convert.ToHexStringLower(key),
    }.ToString();

    /// <summary>True for an unencrypted SQLite file (starts with the standard header).</summary>
    public static bool IsPlaintext(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length < PlainHeader.Length) return false;
        // Share with SQLite's own handles: on Windows File.OpenRead fails while a connection is open.
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> header = stackalloc byte[16];
        f.ReadExactly(header);
        return header.SequenceEqual(PlainHeader);
    }

    /// <summary>Writes a copy of <paramref name="sourcePath"/> to <paramref name="destinationPath"/>, re-keyed (null = plaintext).</summary>
    public static void Export(string sourcePath, byte[]? sourceKey, string destinationPath, byte[]? destinationKey)
    {
        SqliteSetup.EnsureInitialized();
        if (File.Exists(destinationPath)) File.Delete(destinationPath);
        using (var conn = new SqliteConnection(ConnectionString(sourcePath, sourceKey) + ";Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "ATTACH DATABASE $path AS target KEY $key; SELECT sqlcipher_export('target'); DETACH DATABASE target;";
            cmd.Parameters.AddWithValue("$path", destinationPath);
            cmd.Parameters.AddWithValue("$key", destinationKey is null ? "" : Convert.ToHexStringLower(destinationKey));
            cmd.ExecuteNonQuery();
        }
        // The exported copy must be self-contained (no -wal/-shm beside it).
        Checkpoint(destinationPath, destinationKey);
    }

    /// <summary>Flushes the WAL into the main file so the .db file alone is complete.</summary>
    public static void Checkpoint(string path, byte[]? key)
    {
        SqliteSetup.EnsureInitialized();
        using var conn = new SqliteConnection(ConnectionString(path, key) + ";Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        cmd.ExecuteNonQuery();
    }

    /// <summary>Replaces <paramref name="target"/> with <paramref name="replacement"/> and removes stale WAL files.</summary>
    public static void Replace(string replacement, string target)
    {
        SqliteConnection.ClearAllPools();
        DeleteSidecars(target);
        File.Move(replacement, target, overwrite: true);
    }

    public static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        DeleteSidecars(path);
        if (File.Exists(path)) File.Delete(path);
    }

    private static void DeleteSidecars(string path)
    {
        foreach (var suffix in new[] { "-wal", "-shm" })
            if (File.Exists(path + suffix)) File.Delete(path + suffix);
    }
}
