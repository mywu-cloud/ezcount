using System.Security.Cryptography;
using LittleLedger.Core.Backup;
using LittleLedger.Data.Backup;
using LittleLedger.Data.Security;

namespace LittleLedger.Api.Tests;

public class BackupArchiveTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ll-archive-").FullName;
    private static readonly BackupKey Key = BackupKey.FromPassword("backup-pass-1", iterations: 1000);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string P(string name) => Path.Combine(_dir, name);

    private string WriteSample(int bytes, out byte[] content)
    {
        // Half random (incompressible) so the archive spans several 1 MiB chunks.
        content = new byte[bytes];
        RandomNumberGenerator.Fill(content.AsSpan(0, bytes / 2));
        File.WriteAllBytes(P("book.db"), content);
        BackupArchive.Write(P("book.db"), P("a.llbak"), Key, Guid.NewGuid(), DateTimeOffset.UnixEpoch, BackupKind.Manual, "0.1.0", "20261205_Initial");
        return P("a.llbak");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(3 * 1024 * 1024 + 17)]
    public void Round_trips(int size)
    {
        var archive = WriteSample(size, out var content);

        var header = BackupArchive.Extract(archive, Key, P("out.db"));

        Assert.Equal(content, File.ReadAllBytes(P("out.db")));
        Assert.Equal(Key.KeyId, header.KeyId);
        Assert.Equal("20261205_Initial", header.SchemaVersion);
        Assert.Equal(BackupKind.Manual, BackupArchive.ReadHeader(archive).Kind);
    }

    [Fact]
    public void Same_password_and_salt_give_the_same_key_so_another_computer_can_restore()
    {
        var archive = WriteSample(1000, out var content);
        var header = BackupArchive.ReadHeader(archive);

        var rederived = BackupKey.FromPassword("backup-pass-1", Convert.FromBase64String(header.Salt), header.Iterations);
        BackupArchive.Extract(archive, rederived, P("out.db"));

        Assert.Equal(content, File.ReadAllBytes(P("out.db")));
        Assert.Equal(Key.KeyId, BackupKey.FromStored(Key.ToStored()).KeyId);
    }

    [Fact]
    public void Wrong_password_fails()
    {
        var archive = WriteSample(1000, out _);
        var header = BackupArchive.ReadHeader(archive);
        var wrong = BackupKey.FromPassword("backup-pass-2", Convert.FromBase64String(header.Salt), header.Iterations);

        Assert.Throws<BackupFormatException>(() => BackupArchive.Extract(archive, wrong, P("out.db")));
        Assert.Throws<BackupFormatException>(() => BackupArchive.Extract(archive, BackupKey.FromPassword("x", iterations: 1000), P("out.db")));
    }

    [Fact]
    public void Altered_or_truncated_files_fail()
    {
        var archive = WriteSample(3 * 1024 * 1024, out _);
        var bytes = File.ReadAllBytes(archive);

        var flipped = (byte[])bytes.Clone();
        flipped[^100] ^= 1;
        File.WriteAllBytes(P("flipped.llbak"), flipped);
        Assert.Throws<BackupFormatException>(() => BackupArchive.Extract(P("flipped.llbak"), Key, P("out.db")));

        // Drop the last chunk entirely: every remaining chunk is intact but the end marker is missing.
        var firstChunkEnd = bytes.Length - (int)(bytes.Length - 6 - 4 - BitConverter.ToUInt32(bytes, 6)) + 4 + 1024 * 1024 + 16;
        File.WriteAllBytes(P("short.llbak"), bytes[..firstChunkEnd]);
        Assert.Throws<BackupFormatException>(() => BackupArchive.Extract(P("short.llbak"), Key, P("out.db")));

        var header = (byte[])bytes.Clone();
        var at = Array.IndexOf(header, (byte)'0', 10); // somewhere inside the JSON header
        header[at] = (byte)'1';
        File.WriteAllBytes(P("header.llbak"), header);
        Assert.Throws<BackupFormatException>(() => BackupArchive.Extract(P("header.llbak"), Key, P("out.db")));

        File.WriteAllBytes(P("junk.llbak"), "hello"u8.ToArray());
        Assert.Throws<BackupFormatException>(() => BackupArchive.ReadHeader(P("junk.llbak")));
    }
}

public class KeyStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ll-keys-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static void RoundTrip(IKeyStore store)
    {
        var name = "test-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Assert.Null(store.Get(name));
            var value = RandomNumberGenerator.GetBytes(32);
            store.Set(name, value);
            Assert.Equal(value, store.Get(name));
            var other = RandomNumberGenerator.GetBytes(32);
            store.Set(name, other);
            Assert.Equal(other, store.Get(name));
        }
        finally
        {
            store.Delete(name);
        }
        Assert.Null(store.Get(name));
    }

    [Fact]
    public void File_store_round_trips_with_owner_only_permissions()
    {
        var store = new FileKeyStore(_dir);
        RoundTrip(store);
        store.Set("perm-check", [1, 2, 3]);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_dir, "perm-check.key")));
        Assert.Throws<ArgumentException>(() => store.Get("../escape"));
    }

    /// <summary>The store the installed program uses on this platform (DPAPI on Windows, Keychain on macOS).</summary>
    [Fact]
    public void Platform_store_round_trips()
    {
        var store = KeyStores.Create(new Data.StorageOptions { DataDirectory = _dir });
        RoundTrip(store);
        if (OperatingSystem.IsWindows())
        {
            Assert.IsType<DpapiKeyStore>(store);
            store.Set("dpapi-check", [9, 9, 9]);
            Assert.NotEqual([9, 9, 9], File.ReadAllBytes(Path.Combine(_dir, "keys", "dpapi-check.dpapi")));
            store.Delete("dpapi-check");
        }
        if (OperatingSystem.IsMacOS()) Assert.IsType<MacKeychainKeyStore>(store);
    }
}
