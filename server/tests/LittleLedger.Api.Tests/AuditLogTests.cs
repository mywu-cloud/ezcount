using System.Net;
using System.Net.Http.Json;
using LittleLedger.Core.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class AuditLogTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;

    public async Task InitializeAsync() => _admin = await _factory.CreateAdminClientAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private async Task<int> ExecuteSqlAsync(string sql)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Database.ExecuteSqlRawAsync(sql);
    }

    /// <summary>Simulates someone editing the database file directly (bypassing the append-only triggers).</summary>
    private async Task TamperAsync(string sql)
    {
        await ExecuteSqlAsync("DROP TRIGGER audit_log_no_update; DROP TRIGGER audit_log_no_delete;");
        await ExecuteSqlAsync(sql);
    }

    [Fact]
    public async Task Query_filters_by_a_list_of_actions()
    {
        await _admin.PostOkAsync("/api/v1/users", TestData.User("amy"));

        var page = await (await _admin.GetAsync("/api/v1/audit-log?action=login,%20logout,login_failed")).ReadJsonAsync();
        var actions = page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("action").GetString()).ToList();

        Assert.NotEmpty(actions);
        Assert.All(actions, a => Assert.Contains(a, new[] { "login", "logout", "login_failed" }));
    }

    [Fact]
    public async Task Verify_reports_an_intact_chain()
    {
        await _admin.PostOkAsync("/api/v1/users", TestData.User("amy"));

        var result = await (await _admin.GetAsync("/api/v1/audit-log/verify")).ReadJsonAsync();

        Assert.True(result.GetProperty("valid").GetBoolean());
        Assert.True(result.GetProperty("checked").GetInt64() >= 5);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, result.GetProperty("brokenAtId").ValueKind);
        Assert.Contains("沒有發現竄改", result.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Verify_reports_where_a_tampered_row_is()
    {
        await _admin.PostOkAsync("/api/v1/users", TestData.User("amy"));
        await _admin.PostOkAsync("/api/v1/users", TestData.User("bob"));
        await TamperAsync("UPDATE audit_log SET after = replace(after, 'amy', 'eve') WHERE entity = 'user' AND after LIKE '%amy%';");
        long tamperedId;
        using (var scope = _factory.Services.CreateScope())
            tamperedId = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().AuditLog
                .Where(a => a.After!.Contains("eve")).Select(a => a.Id).SingleAsync();

        var result = await (await _admin.GetAsync("/api/v1/audit-log/verify")).ReadJsonAsync();

        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.Equal(tamperedId, result.GetProperty("brokenAtId").GetInt64());
        Assert.Equal("hash_mismatch", result.GetProperty("reason").GetString());
        Assert.Equal(tamperedId - 1, result.GetProperty("checked").GetInt64());
        Assert.Contains($"第 {tamperedId} 筆", result.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Verify_reports_a_deleted_row()
    {
        await _admin.PostOkAsync("/api/v1/users", TestData.User("amy"));
        await TamperAsync("DELETE FROM audit_log WHERE id = 3;");

        var result = await (await _admin.GetAsync("/api/v1/audit-log/verify")).ReadJsonAsync();

        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.Equal(4, result.GetProperty("brokenAtId").GetInt64());
        Assert.Equal("missing_entries", result.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Query_filters_by_entity_user_and_date_newest_first()
    {
        var amy = await _admin.PostOkAsync("/api/v1/users", TestData.User("amy"));
        _factory.Clock.Advance(TimeSpan.FromDays(2));
        var relogin = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login",
            new { username = ApiFactory.AdminUsername, password = ApiFactory.AdminPassword });
        _admin = _factory.CreateClient(relogin.GetProperty("accessToken").GetString()!);
        await _admin.PostOkAsync("/api/v1/users", TestData.User("bob"));

        var all = await (await _admin.GetAsync("/api/v1/audit-log")).ReadJsonAsync();
        var ids = all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt64()).ToList();
        Assert.Equal(ids.OrderDescending(), ids);
        var first = all.GetProperty("items")[0];
        Assert.Equal(ApiFactory.AdminUsername, first.GetProperty("username").GetString());
        Assert.Equal("bob", first.GetProperty("after").GetProperty("username").GetString());

        var companies = await (await _admin.GetAsync("/api/v1/audit-log?entity=company")).ReadJsonAsync();
        Assert.All(companies.GetProperty("items").EnumerateArray(), i => Assert.Equal("company", i.GetProperty("entity").GetString()));
        Assert.Equal(1, companies.GetProperty("items").GetArrayLength());

        var amyRows = await (await _admin.GetAsync($"/api/v1/audit-log?entityId={amy.GetProperty("id").GetGuid()}")).ReadJsonAsync();
        Assert.Equal("create", amyRows.GetProperty("items")[0].GetProperty("action").GetString());

        // Fake clock starts 2026-12-05 09:00 Taipei; bob was created on 12-07.
        static List<string> Created(System.Text.Json.JsonElement page) => page.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("action").GetString() == "create")
            .Select(i => i.GetProperty("after").GetProperty("username").GetString()!).ToList();
        var day1 = await (await _admin.GetAsync("/api/v1/audit-log?entity=user&from=2026-12-05&to=2026-12-05")).ReadJsonAsync();
        Assert.Equal(["amy", ApiFactory.AdminUsername], Created(day1));
        var day3 = await (await _admin.GetAsync("/api/v1/audit-log?entity=user&from=2026-12-07")).ReadJsonAsync();
        Assert.Equal(["bob"], Created(day3));

        var adminId = first.GetProperty("userId").GetGuid();
        var byUser = await (await _admin.GetAsync($"/api/v1/audit-log?user={adminId}")).ReadJsonAsync();
        Assert.All(byUser.GetProperty("items").EnumerateArray(), i => Assert.Equal(adminId, i.GetProperty("userId").GetGuid()));
    }

    [Fact]
    public async Task Query_pages_with_before_id()
    {
        await _admin.PostOkAsync("/api/v1/users", TestData.User("amy"));
        var page1 = await (await _admin.GetAsync("/api/v1/audit-log?limit=2")).ReadJsonAsync();
        Assert.Equal(2, page1.GetProperty("items").GetArrayLength());
        var next = page1.GetProperty("nextBeforeId").GetInt64();

        var page2 = await (await _admin.GetAsync($"/api/v1/audit-log?limit=2&beforeId={next}")).ReadJsonAsync();
        Assert.All(page2.GetProperty("items").EnumerateArray(), i => Assert.True(i.GetProperty("id").GetInt64() < next));

        var everything = await (await _admin.GetAsync("/api/v1/audit-log?limit=500")).ReadJsonAsync();
        Assert.Equal(System.Text.Json.JsonValueKind.Null, everything.GetProperty("nextBeforeId").ValueKind);
    }

    [Fact]
    public async Task Query_validates_parameters()
    {
        var bad = await _admin.GetAsync("/api/v1/audit-log?from=115/12/05&limit=9999");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var errors = (await bad.ReadJsonAsync()).GetProperty("errors");
        Assert.True(errors.TryGetProperty("from", out _));
        Assert.True(errors.TryGetProperty("limit", out _));

        var reversed = await _admin.GetAsync("/api/v1/audit-log?from=2026-12-06&to=2026-12-05");
        Assert.Equal(HttpStatusCode.BadRequest, reversed.StatusCode);
    }

    [Fact]
    public async Task Auditor_can_query_and_verify()
    {
        var id = (await _admin.PostOkAsync("/api/v1/users", TestData.User("auditor", "temp-pass-1"))).GetProperty("id").GetGuid();
        await _admin.PutAsJsonAsync($"/api/v1/users/{id}/companies/{_factory.CompanyId}", new { roleId = BuiltInRoles.AuditorId }, ApiFactory.Json);
        var first = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username = "auditor", password = "temp-pass-1" });
        var auditor = _factory.CreateClient(first.GetProperty("accessToken").GetString()!);
        await auditor.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync("/api/v1/audit-log")).StatusCode);
        Assert.True((await (await auditor.GetAsync("/api/v1/audit-log/verify")).ReadJsonAsync()).GetProperty("valid").GetBoolean());
    }
}
