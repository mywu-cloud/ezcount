using System.Net.Http.Json;
using LittleLedger.Core.Audit;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class SystemDbTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync() => _client = await _factory.CreateAdminClientAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private SystemDbContext Db(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<SystemDbContext>();

    [Fact]
    public async Task Migrations_match_the_model()
    {
        using var scope = _factory.Services.CreateScope();
        Assert.False(Db(scope).Database.HasPendingModelChanges(), "Run `dotnet ef migrations add` for model changes.");
        Assert.Empty(await Db(scope).Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Creates_the_system_database_in_wal_mode_with_snake_case_tables()
    {
        Assert.True(File.Exists(Path.Combine(_factory.DataDirectory, "system.db")));
        using var scope = _factory.Services.CreateScope();
        var conn = Db(scope).Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", (string?)await cmd.ExecuteScalarAsync());
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name;";
        var tables = new List<string>();
        await using (var reader = await cmd.ExecuteReaderAsync())
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        foreach (var t in new[] { "companies", "users", "roles", "role_permissions", "user_company_roles", "licenses", "audit_log" })
            Assert.Contains(t, tables);
    }

    [Fact]
    public async Task Seeds_the_seven_builtin_roles_and_matrix()
    {
        var roles = await (await _client.GetAsync("/api/v1/roles")).ReadJsonAsync();
        Assert.Equal(7, roles.GetArrayLength());
        var admin = roles.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == BuiltInRoles.AdministratorId);
        Assert.Equal("系統管理員", admin.GetProperty("name").GetString());
        Assert.True(admin.GetProperty("isBuiltin").GetBoolean());
        Assert.Equal(Modules.All.Count * 7, admin.GetProperty("permissions").GetArrayLength());

        using var scope = _factory.Services.CreateScope();
        var expected = BuiltInRoles.All.Sum(r => r.Permissions.Count);
        Assert.Equal(expected, await Db(scope).RolePermissions.CountAsync());
    }

    [Fact]
    public async Task Every_change_is_audited_in_a_hash_chain()
    {
        var company = await _client.PostOkAsync("/api/v1/companies", TestData.Company());
        var user = await _client.PostOkAsync("/api/v1/users", TestData.User("amy"));
        await _client.PutAsJsonAsync(
            $"/api/v1/users/{user.GetProperty("id").GetGuid()}/companies/{company.GetProperty("id").GetGuid()}",
            new { roleId = BuiltInRoles.AdministratorId }, ApiFactory.Json);

        using var scope = _factory.Services.CreateScope();
        var log = await Db(scope).AuditLog.OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(
            ["create user", "login user", "create company", "create user_company_role", "create user", "create user_company_role"],
            log.Select(x => $"{x.Action} {x.Entity}"));
        var adminId = log[0].UserId;
        Assert.NotNull(adminId);
        Assert.All(log, x => Assert.Equal(adminId, x.UserId));
        Assert.DoesNotContain(log, x => (x.After ?? "").Contains("argon2", StringComparison.OrdinalIgnoreCase));

        var prev = AuditHash.Genesis;
        foreach (var entry in log)
        {
            Assert.Equal(prev, entry.PrevHash);
            var record = new AuditRecord(entry.CompanyId, entry.UserId, entry.At, entry.Device, entry.Action,
                entry.Entity, entry.EntityId, entry.Before, entry.After);
            Assert.Equal(AuditHash.Compute(prev, record), entry.Hash);
            prev = entry.Hash;
        }
    }

    [Fact]
    public async Task Audit_log_rejects_update_and_delete()
    {
        await _client.PostOkAsync("/api/v1/companies", TestData.Company());

        using var scope = _factory.Services.CreateScope();
        var db = Db(scope);
        var count = await db.AuditLog.CountAsync();
        var update = await Assert.ThrowsAsync<SqliteException>(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE audit_log SET action = 'x';"));
        Assert.Contains("append-only", update.Message);
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM audit_log;"));
        Assert.Equal(count, await db.AuditLog.CountAsync());
    }

    [Fact]
    public async Task Failed_requests_leave_no_audit_entry()
    {
        await _client.PostOkAsync("/api/v1/companies", TestData.Company());
        using var scope = _factory.Services.CreateScope();
        var before = await Db(scope).AuditLog.CountAsync();

        var response = await _client.PostAsJsonAsync("/api/v1/companies", TestData.Company("第二家", "04595257"), ApiFactory.Json);

        Assert.Equal(System.Net.HttpStatusCode.PaymentRequired, response.StatusCode);
        Assert.Equal(before, await Db(scope).AuditLog.CountAsync());
        Assert.Equal(1, await Db(scope).Companies.CountAsync());
    }
}
