using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Data.SystemDb;

public static class SystemDbSetup
{
    /// <summary>
    /// Registers the system database. The host registers <see cref="StorageOptions"/>; it is
    /// resolved when the container is built, so tests can point it at a temporary directory.
    /// </summary>
    public static IServiceCollection AddSystemDb(this IServiceCollection services)
    {
        SqliteSetup.EnsureInitialized();
        services.AddSingleton(sp => Security.KeyStores.Create(sp.GetRequiredService<StorageOptions>()));
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<SystemDbContext>((sp, o) => o.UseSqlite(ConnectionString(sp.GetRequiredService<StorageOptions>())));
        services.AddScoped<AuditWriter>();
        services.AddSingleton<CompanyDb.CompanyBooks>();
        return services;
    }

    public static string ConnectionString(StorageOptions storage) => new SqliteConnectionStringBuilder
    {
        DataSource = storage.SystemDatabasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        ForeignKeys = true,
        DefaultTimeout = 30,
    }.ToString();

    /// <summary>Creates the data directory, applies migrations and switches the database to WAL.</summary>
    public static async Task MigrateSystemDbAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        var storage = services.GetRequiredService<StorageOptions>();
        Directory.CreateDirectory(storage.ResolveDataDirectory());
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        await db.Database.MigrateAsync(ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a write transaction. On SQLite this is
    /// BEGIN IMMEDIATE (Microsoft.Data.Sqlite's non-deferred transaction), so counts read
    /// inside cannot be invalidated by a concurrent writer before COMMIT.
    /// </summary>
    public static async Task<T> InWriteTransactionAsync<T>(this DbContext db, Func<Task<T>> work, CancellationToken ct = default)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        var result = await work();
        await tx.CommitAsync(ct);
        return result;
    }
}
