using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Data.CompanyDb;

/// <summary>
/// Opens a company's book file (companies.db_location). The file is created and migrated on
/// first use and switched to WAL. Each call returns a new context; dispose it.
/// Encryption (SQLCipher) is not applied yet — see docs/00-decisions.md.
/// </summary>
public sealed class CompanyBooks
{
    private readonly ConcurrentDictionary<string, Lazy<Task>> _ready = new(StringComparer.Ordinal);

    public async Task<CompanyDbContext> OpenAsync(string dbLocation, CancellationToken ct = default)
    {
        var path = Path.GetFullPath(dbLocation);
        await _ready.GetOrAdd(path, p => new Lazy<Task>(() => PrepareAsync(p))).Value.WaitAsync(ct);
        return Create(path);
    }

    private static CompanyDbContext Create(string path) =>
        new(new DbContextOptionsBuilder<CompanyDbContext>().UseSqlite(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            DefaultTimeout = 30,
        }.ToString()).Options);

    private async Task PrepareAsync(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var db = Create(path);
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        }
        catch
        {
            _ready.TryRemove(path, out _); // let the next request retry
            throw;
        }
    }
}
