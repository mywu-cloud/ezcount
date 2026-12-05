using System.Collections.Concurrent;
using LittleLedger.Data.Security;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Data.CompanyDb;

/// <summary>The book's encryption key is gone (for example the data folder was copied to another computer).</summary>
public sealed class BookKeyMissingException(Guid companyId)
    : Exception($"The encryption key for company {companyId} is missing.")
{
    public Guid CompanyId { get; } = companyId;
}

/// <summary>
/// Opens a company's book (companies.db_location), encrypted with SQLCipher. The file is
/// created and migrated on first use and switched to WAL; a plaintext book from an earlier
/// version is encrypted in place. Each call returns a new context; dispose it.
/// </summary>
public sealed class CompanyBooks(IKeyStore keys)
{
    private readonly ConcurrentDictionary<string, Lazy<Task>> _ready = new(StringComparer.Ordinal);

    public static string KeyName(Guid companyId) => $"book-{companyId:N}";

    /// <summary>Migration ids this program knows; a backup with a newer one cannot be restored.</summary>
    public static IReadOnlySet<string> KnownMigrations { get; } = LoadKnownMigrations();

    private static HashSet<string> LoadKnownMigrations()
    {
        SqliteSetup.EnsureInitialized();
        using var db = new CompanyDbContext(new DbContextOptionsBuilder<CompanyDbContext>().UseSqlite("Data Source=:memory:").Options);
        return db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
    }

    public async Task<CompanyDbContext> OpenAsync(Guid companyId, string dbLocation, CancellationToken ct = default)
    {
        var path = Path.GetFullPath(dbLocation);
        await _ready.GetOrAdd(path, p => new Lazy<Task>(() => PrepareAsync(companyId, p))).Value.WaitAsync(ct);
        return Create(path, keys.Get(KeyName(companyId)) ?? throw new BookKeyMissingException(companyId));
    }

    /// <summary>The key of an existing book, or a new one stored for it.</summary>
    public byte[] GetOrCreateKey(Guid companyId)
    {
        var key = keys.Get(KeyName(companyId));
        if (key is not null) return key;
        key = BookFiles.NewKey();
        keys.Set(KeyName(companyId), key);
        return key;
    }

    public byte[] GetKey(Guid companyId) => keys.Get(KeyName(companyId)) ?? throw new BookKeyMissingException(companyId);

    /// <summary>Call after replacing a book file so the next open migrates it again.</summary>
    public void Invalidate(string dbLocation) => _ready.TryRemove(Path.GetFullPath(dbLocation), out _);

    /// <summary>Removes a book file and its key (sandboxes only).</summary>
    public void DeleteBook(Guid companyId, string dbLocation)
    {
        Invalidate(dbLocation);
        BookFiles.Delete(Path.GetFullPath(dbLocation));
        keys.Delete(KeyName(companyId));
    }

    internal static CompanyDbContext Create(string path, byte[] key) =>
        new(new DbContextOptionsBuilder<CompanyDbContext>().UseSqlite(BookFiles.ConnectionString(path, key)).Options);

    private async Task PrepareAsync(Guid companyId, string path)
    {
        try
        {
            SqliteSetup.EnsureInitialized();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var key = keys.Get(KeyName(companyId));
            if (key is null)
            {
                if (File.Exists(path) && !BookFiles.IsPlaintext(path)) throw new BookKeyMissingException(companyId);
                key = GetOrCreateKey(companyId);
            }
            if (BookFiles.IsPlaintext(path)) EncryptInPlace(path, key);

            await using var db = Create(path, key);
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        }
        catch
        {
            _ready.TryRemove(path, out _); // let the next request retry
            throw;
        }
    }

    private static void EncryptInPlace(string path, byte[] key)
    {
        BookFiles.Checkpoint(path, null);
        var encrypted = path + ".encrypting";
        BookFiles.Export(path, null, encrypted, key);
        BookFiles.Replace(encrypted, path);
    }
}
