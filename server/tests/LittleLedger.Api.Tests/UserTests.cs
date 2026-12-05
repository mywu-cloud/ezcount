using System.Net;
using System.Net.Http.Json;
using LittleLedger.Api.Security;
using LittleLedger.Core.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class UserTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync() => _client = await _factory.CreateAdminClientAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Creates_a_user_without_exposing_secrets()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/users", TestData.User("amy"), ApiFactory.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("passwordHash", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("correct-horse", json);
        Assert.DoesNotContain("totpSecret", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("argon2", json);
        var body = await response.ReadJsonAsync();
        Assert.True(body.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal("active", body.GetProperty("status").GetString());
        Assert.False(body.GetProperty("totpEnabled").GetBoolean());
    }

    [Fact]
    public async Task Stores_the_password_as_argon2id()
    {
        var body = await _client.PostOkAsync("/api/v1/users", TestData.User("amy", "s3cret-pass"));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var stored = await db.Users.SingleAsync(u => u.Id == body.GetProperty("id").GetGuid());
        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", stored.PasswordHash);
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        Assert.True(hasher.Verify("s3cret-pass", stored.PasswordHash));
        Assert.False(hasher.Verify("s3cret-pasS", stored.PasswordHash));
    }

    [Fact]
    public async Task Trial_rejects_the_fourth_user_with_402()
    {
        // The administrator created by the setup wizard is user 1.
        foreach (var name in new[] { "amy", "bob" }) await _client.PostOkAsync("/api/v1/users", TestData.User(name));

        var response = await _client.PostAsJsonAsync("/api/v1/users", TestData.User("dan"), ApiFactory.Json);

        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
        var problem = await response.ReadJsonAsync();
        Assert.Equal("TRIAL_USER_LIMIT", problem.GetProperty("code").GetString());
        Assert.Equal(3, problem.GetProperty("used").GetInt32());
        Assert.Equal(3, problem.GetProperty("limit").GetInt32());
    }

    [Fact]
    public async Task Disabled_users_still_count_toward_the_trial_limit()
    {
        var amy = await _client.PostOkAsync("/api/v1/users", TestData.User("amy"));
        await _client.PostOkAsync("/api/v1/users", TestData.User("bob"));

        using var disable = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/users/{amy.GetProperty("id").GetGuid()}")
        {
            Content = JsonContent.Create(new { displayName = "Amy", status = "disabled" }, options: ApiFactory.Json),
        };
        disable.Headers.TryAddWithoutValidation("If-Match", "1");
        var disabled = await _client.SendAsync(disable);
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        Assert.Equal("disabled", (await disabled.ReadJsonAsync()).GetProperty("status").GetString());

        var response = await _client.PostAsJsonAsync("/api/v1/users", TestData.User("dan"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
    }

    [Fact]
    public async Task Usernames_are_unique_ignoring_case()
    {
        await _client.PostOkAsync("/api/v1/users", TestData.User("Amy"));

        var response = await _client.PostAsJsonAsync("/api/v1/users", TestData.User("amy"), ApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.ReadJsonAsync()).GetProperty("errors").TryGetProperty("username", out _));
    }

    [Fact]
    public async Task Validates_username_and_password()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/users",
            new { username = "a b", displayName = "", email = "nope", password = "short" }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.ReadJsonAsync()).GetProperty("errors");
        foreach (var field in new[] { "username", "displayName", "email", "password" })
            Assert.True(errors.TryGetProperty(field, out _), field);
    }

    [Fact]
    public async Task Assigns_a_role_and_data_scope_per_company()
    {
        var company = await _client.PostOkAsync("/api/v1/companies", TestData.Company());
        var user = await _client.PostOkAsync("/api/v1/users", TestData.User("amy"));
        var cid = company.GetProperty("id").GetGuid();
        var uid = user.GetProperty("id").GetGuid();
        var dept = Guid.NewGuid();

        var response = await _client.PutAsJsonAsync($"/api/v1/users/{uid}/companies/{cid}", new
        {
            roleId = BuiltInRoles.AccountantId,
            deptScope = new[] { dept },
            approveLimit = "50000.00",
            canViewSensitive = false,
        }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var assignment = await response.ReadJsonAsync();
        Assert.Equal("50000.00", assignment.GetProperty("approveLimit").GetString());
        Assert.Equal(dept, assignment.GetProperty("deptScope")[0].GetGuid());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, assignment.GetProperty("warehouseScope").ValueKind);

        var fetched = await (await _client.GetAsync($"/api/v1/users/{uid}")).ReadJsonAsync();
        Assert.Equal(BuiltInRoles.AccountantId, fetched.GetProperty("companies")[0].GetProperty("roleId").GetGuid());
        Assert.Equal(1, fetched.GetProperty("companies").GetArrayLength());

        // Changing an existing assignment needs its version.
        var change = new { roleId = BuiltInRoles.AuditorId };
        Assert.Equal(HttpStatusCode.PreconditionRequired,
            (await _client.PutAsJsonAsync($"/api/v1/users/{uid}/companies/{cid}", change, ApiFactory.Json)).StatusCode);
        using var withVersion = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/users/{uid}/companies/{cid}")
        {
            Content = JsonContent.Create(change, options: ApiFactory.Json),
        };
        withVersion.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        var changed = await (await _client.SendAsync(withVersion)).ReadJsonAsync();
        Assert.Equal(BuiltInRoles.AuditorId, changed.GetProperty("roleId").GetGuid());
        Assert.Equal(2, changed.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Money_must_be_sent_as_a_string()
    {
        var company = await _client.PostOkAsync("/api/v1/companies", TestData.Company());
        var user = await _client.PostOkAsync("/api/v1/users", TestData.User("amy"));

        var response = await _client.PutAsJsonAsync(
            $"/api/v1/users/{user.GetProperty("id").GetGuid()}/companies/{company.GetProperty("id").GetGuid()}",
            new { roleId = BuiltInRoles.AccountantId, approveLimit = 50000.5 }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("字串", (await response.ReadJsonAsync()).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Unknown_role_is_rejected()
    {
        var company = await _client.PostOkAsync("/api/v1/companies", TestData.Company());
        var user = await _client.PostOkAsync("/api/v1/users", TestData.User("amy"));

        var response = await _client.PutAsJsonAsync(
            $"/api/v1/users/{user.GetProperty("id").GetGuid()}/companies/{company.GetProperty("id").GetGuid()}",
            new { roleId = Guid.NewGuid() }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.ReadJsonAsync()).GetProperty("errors").TryGetProperty("roleId", out _));
    }
}
