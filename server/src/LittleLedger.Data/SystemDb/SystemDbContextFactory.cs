using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LittleLedger.Data.SystemDb;

/// <summary>Used by `dotnet ef migrations` only.</summary>
public sealed class SystemDbContextFactory : IDesignTimeDbContextFactory<SystemDbContext>
{
    public SystemDbContext CreateDbContext(string[] args)
    {
        SqliteSetup.EnsureInitialized();
        return
        new(new DbContextOptionsBuilder<SystemDbContext>().UseSqlite("Data Source=design-time.db").Options);
    }
}
