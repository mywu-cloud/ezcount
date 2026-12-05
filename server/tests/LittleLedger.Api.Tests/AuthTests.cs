using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleLedger.Core.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class AuthTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;

    public async Task InitializeAsync() => _admin = await _factory.CreateAdminClientAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private Task<HttpResponseMessage> LoginAsync(string username, string password) =>
        _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { username, password }, ApiFactory.Json);

    private async Task<JsonElement> LoginOkAsync(string username, string password)
    {
        var response = await LoginAsync(username, password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadJsonAsync();
    }

    private static string Access(JsonElement signedIn) => signedIn.GetProperty("accessToken").GetString()!;
    private static string Refresh(JsonElement signedIn) => signedIn.GetProperty("refreshToken").GetString()!;

    private static async Task<string?> CodeOf(HttpResponseMessage r) => (await r.ReadJsonAsync()).GetProperty("code").GetString();

    private async Task<Guid> CreateUserAsync(string username, string password = "temp-pass-1")
    {
        var user = await _admin.PostOkAsync("/api/v1/users", TestData.User(username, password));
        return user.GetProperty("id").GetGuid();
    }

    /// <summary>Signs in a user created with a temporary password and replaces it.</summary>
    private async Task<JsonElement> ActivateAsync(string username, string temp = "temp-pass-1", string final = "final-pass-1")
    {
        var first = await LoginOkAsync(username, temp);
        var change = await _factory.CreateClient(Access(first)).PostAsJsonAsync("/api/v1/auth/change-password",
            new { currentPassword = temp, newPassword = final }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        return await LoginOkAsync(username, final);
    }

    // ---------- setup wizard: first administrator ----------

    [Fact]
    public async Task Setup_creates_the_first_admin_once()
    {
        using var fresh = new ApiFactory();
        var client = fresh.CreateClient();
        Assert.True((await (await client.GetAsync("/api/v1/setup/status")).ReadJsonAsync()).GetProperty("needsAdmin").GetBoolean());

        var created = await client.PostAsJsonAsync("/api/v1/setup/admin",
            new { username = "owner", displayName = "老闆", password = "owner-pass-1" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var signedIn = await created.ReadJsonAsync();
        Assert.False(signedIn.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await fresh.CreateClient(Access(signedIn)).GetAsync("/api/v1/companies")).StatusCode);

        var status = await (await client.GetAsync("/api/v1/setup/status")).ReadJsonAsync();
        Assert.False(status.GetProperty("needsAdmin").GetBoolean());
        Assert.Equal("trial", status.GetProperty("edition").GetString());

        var again = await client.PostAsJsonAsync("/api/v1/setup/admin",
            new { username = "intruder", displayName = "X", password = "intruder-pass" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("SETUP_COMPLETED", await CodeOf(again));
    }

    // ---------- login and lockout ----------

    [Fact]
    public async Task Login_returns_tokens_with_the_documented_lifetimes()
    {
        var signedIn = await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);

        Assert.Equal("ok", signedIn.GetProperty("status").GetString());
        Assert.StartsWith("lla_", Access(signedIn));
        Assert.StartsWith("llr_", Refresh(signedIn));
        var now = _factory.Clock.GetUtcNow();
        Assert.Equal(now.AddMinutes(15), signedIn.GetProperty("accessExpiresAt").GetDateTimeOffset());
        Assert.Equal(now.AddHours(8), signedIn.GetProperty("refreshExpiresAt").GetDateTimeOffset());
        Assert.Equal(ApiFactory.AdminUsername, signedIn.GetProperty("user").GetProperty("username").GetString());
    }

    [Fact]
    public async Task Username_is_case_insensitive_but_password_is_not()
    {
        await LoginOkAsync("ADMIN", ApiFactory.AdminPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync("admin", ApiFactory.AdminPassword.ToUpperInvariant())).StatusCode);
    }

    [Fact]
    public async Task Unknown_user_and_wrong_password_look_the_same()
    {
        var wrong = await (await LoginAsync(ApiFactory.AdminUsername, "nope-nope")).ReadJsonAsync();
        var unknown = await (await LoginAsync("ghost", "nope-nope")).ReadJsonAsync();

        Assert.Equal("INVALID_CREDENTIALS", wrong.GetProperty("code").GetString());
        Assert.Equal(wrong.GetProperty("code").GetString(), unknown.GetProperty("code").GetString());
        Assert.Equal(wrong.GetProperty("detail").GetString(), unknown.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_for_fifteen_minutes()
    {
        for (var i = 1; i <= 4; i++)
            Assert.Equal("INVALID_CREDENTIALS", await CodeOf(await LoginAsync(ApiFactory.AdminUsername, "wrong-" + i)));

        var fifth = await LoginAsync(ApiFactory.AdminUsername, "wrong-5");
        Assert.Equal(HttpStatusCode.Unauthorized, fifth.StatusCode);

        // Locked: even the right password is refused.
        var locked = await LoginAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);
        Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
        var problem = await locked.ReadJsonAsync();
        Assert.Equal("ACCOUNT_LOCKED", problem.GetProperty("code").GetString());
        Assert.Contains("15 分鐘", problem.GetProperty("detail").GetString());

        _factory.Clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(HttpStatusCode.Locked, (await LoginAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword)).StatusCode);

        _factory.Clock.Advance(TimeSpan.FromMinutes(1));
        await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);

        using var scope = _factory.Services.CreateScope();
        var actions = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().AuditLog
            .Where(a => a.Action == "account_locked").CountAsync();
        Assert.Equal(1, actions);
    }

    [Fact]
    public async Task Successful_login_resets_the_failure_count()
    {
        for (var i = 0; i < 4; i++) await LoginAsync(ApiFactory.AdminUsername, "wrong");
        await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);
        for (var i = 0; i < 4; i++) await LoginAsync(ApiFactory.AdminUsername, "wrong");

        await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);
    }

    [Fact]
    public async Task Disabled_and_expired_accounts_cannot_sign_in_and_lose_their_sessions()
    {
        var amyId = await CreateUserAsync("amy");
        var amy = await ActivateAsync("amy");
        var amyClient = _factory.CreateClient(Access(amy));
        Assert.Equal(HttpStatusCode.OK, (await amyClient.GetAsync("/api/v1/companies")).StatusCode);

        var current = await (await _admin.GetAsync($"/api/v1/users/{amyId}")).ReadJsonAsync();
        using var disable = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/users/{amyId}")
        {
            Content = JsonContent.Create(new { displayName = "Amy", status = "disabled" }, options: ApiFactory.Json),
        };
        disable.Headers.TryAddWithoutValidation("If-Match", current.GetProperty("version").GetInt32().ToString());
        Assert.Equal(HttpStatusCode.OK, (await _admin.SendAsync(disable)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await amyClient.GetAsync("/api/v1/companies")).StatusCode);
        var login = await LoginAsync("amy", "final-pass-1");
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        Assert.Equal("ACCOUNT_DISABLED", await CodeOf(login));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh",
            new { refreshToken = Refresh(amy) }, ApiFactory.Json)).StatusCode);

        var bobId = await CreateUserAsync("bob");
        current = await (await _admin.GetAsync($"/api/v1/users/{bobId}")).ReadJsonAsync();
        using var expire = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/users/{bobId}")
        {
            Content = JsonContent.Create(new { displayName = "Bob", status = "active", expiresAt = "2026-12-04" }, options: ApiFactory.Json),
        };
        expire.Headers.TryAddWithoutValidation("If-Match", current.GetProperty("version").GetInt32().ToString());
        Assert.Equal(HttpStatusCode.OK, (await _admin.SendAsync(expire)).StatusCode);
        Assert.Equal("ACCOUNT_EXPIRED", await CodeOf(await LoginAsync("bob", "temp-pass-1")));
    }

    // ---------- first login: forced password change ----------

    [Fact]
    public async Task First_login_must_change_the_temporary_password()
    {
        await CreateUserAsync("amy", "temp-pass-1");
        var first = await LoginOkAsync("amy", "temp-pass-1");
        Assert.True(first.GetProperty("mustChangePassword").GetBoolean());
        var amy = _factory.CreateClient(Access(first));

        var blocked = await amy.GetAsync("/api/v1/companies");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal("PASSWORD_CHANGE_REQUIRED", await CodeOf(blocked));

        var wrongCurrent = await amy.PostAsJsonAsync("/api/v1/auth/change-password",
            new { currentPassword = "nope-nope", newPassword = "final-pass-1" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, wrongCurrent.StatusCode);
        Assert.True((await wrongCurrent.ReadJsonAsync()).GetProperty("errors").TryGetProperty("currentPassword", out _));

        var same = await amy.PostAsJsonAsync("/api/v1/auth/change-password",
            new { currentPassword = "temp-pass-1", newPassword = "temp-pass-1" }, ApiFactory.Json);
        Assert.Equal("新密碼不可與目前密碼相同。",
            (await same.ReadJsonAsync()).GetProperty("errors").GetProperty("newPassword")[0].GetString());

        var ok = await amy.PostAsJsonAsync("/api/v1/auth/change-password",
            new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await amy.GetAsync("/api/v1/companies")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync("amy", "temp-pass-1")).StatusCode);
        Assert.False((await LoginOkAsync("amy", "final-pass-1")).GetProperty("mustChangePassword").GetBoolean());
    }

    [Fact]
    public async Task Changing_the_password_signs_out_other_sessions()
    {
        var a = await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);
        var b = await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);

        var change = await _factory.CreateClient(Access(a)).PostAsJsonAsync("/api/v1/auth/change-password",
            new { currentPassword = ApiFactory.AdminPassword, newPassword = "brand-new-pass" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient(Access(a)).GetAsync("/api/v1/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient(Access(b)).GetAsync("/api/v1/roles")).StatusCode);
    }

    // ---------- access / refresh tokens ----------

    [Fact]
    public async Task Access_token_expires_after_fifteen_minutes_and_refresh_rotates_tokens()
    {
        var signedIn = await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);
        _factory.Clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient(Access(signedIn)).GetAsync("/api/v1/roles")).StatusCode);

        var refreshed = await _factory.CreateClient().PostOkAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(signedIn) });
        Assert.NotEqual(Access(signedIn), Access(refreshed));
        Assert.NotEqual(Refresh(signedIn), Refresh(refreshed));
        Assert.Equal(signedIn.GetProperty("refreshExpiresAt").GetDateTimeOffset(), refreshed.GetProperty("refreshExpiresAt").GetDateTimeOffset());
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient(Access(refreshed)).GetAsync("/api/v1/roles")).StatusCode);
    }

    [Fact]
    public async Task Replaying_an_old_refresh_token_ends_the_session()
    {
        var signedIn = await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);
        var refreshed = await _factory.CreateClient().PostOkAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(signedIn) });

        var replay = await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(signedIn) }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient(Access(refreshed)).GetAsync("/api/v1/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh",
            new { refreshToken = Refresh(refreshed) }, ApiFactory.Json)).StatusCode);
    }

    [Fact]
    public async Task Sign_in_lasts_at_most_eight_hours()
    {
        var signedIn = await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);
        var token = Refresh(signedIn);
        for (var i = 0; i < 31; i++) // refresh every 15 minutes for 7h45m
        {
            _factory.Clock.Advance(TimeSpan.FromMinutes(15));
            token = Refresh(await _factory.CreateClient().PostOkAsync("/api/v1/auth/refresh", new { refreshToken = token }));
        }
        _factory.Clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh",
            new { refreshToken = token }, ApiFactory.Json)).StatusCode);
    }

    [Fact]
    public async Task Logout_revokes_both_tokens()
    {
        var signedIn = await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);
        var client = _factory.CreateClient(Access(signedIn));

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/logout", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh",
            new { refreshToken = Refresh(signedIn) }, ApiFactory.Json)).StatusCode);
    }

    [Fact]
    public async Task Garbage_tokens_are_rejected()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient("lla_not-a-real-token").GetAsync("/api/v1/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient("llr_wrong-kind").GetAsync("/api/v1/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh",
            new { refreshToken = "lla_access-token-is-not-a-refresh-token" }, ApiFactory.Json)).StatusCode);
    }

    // ---------- TOTP (optional) ----------

    private async Task<byte[]> EnableTotpAsync(HttpClient client)
    {
        var setup = await client.PostOkAsync("/api/v1/auth/totp/setup", new { });
        var secret = Base32.Decode(setup.GetProperty("secret").GetString()!);
        Assert.StartsWith("otpauth://totp/", setup.GetProperty("otpauthUri").GetString());
        var code = Totp.Compute(secret, Totp.StepAt(_factory.Clock.GetUtcNow()));
        var enable = await client.PostAsJsonAsync("/api/v1/auth/totp/enable", new { code }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.NoContent, enable.StatusCode);
        _factory.Clock.Advance(TimeSpan.FromSeconds(30));
        return secret;
    }

    private string CurrentCode(byte[] secret) => Totp.Compute(secret, Totp.StepAt(_factory.Clock.GetUtcNow()));

    [Fact]
    public async Task Totp_adds_a_second_step_to_login()
    {
        var secret = await EnableTotpAsync(_admin);

        var first = await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword);
        Assert.Equal("totp_required", first.GetProperty("status").GetString());
        Assert.False(first.TryGetProperty("accessToken", out _));
        var challenge = first.GetProperty("challengeToken").GetString();

        var wrong = await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/totp", new { challengeToken = challenge, code = "000000" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal("INVALID_TOTP", await CodeOf(wrong));

        var ok = await _factory.CreateClient().PostOkAsync("/api/v1/auth/totp", new { challengeToken = challenge, code = CurrentCode(secret) });
        Assert.Equal("ok", ok.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient(Access(ok)).GetAsync("/api/v1/roles")).StatusCode);

        // The challenge is single-use.
        var reuse = await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/totp", new { challengeToken = challenge, code = CurrentCode(secret) }, ApiFactory.Json);
        Assert.Equal("TOTP_CHALLENGE_EXPIRED", await CodeOf(reuse));
    }

    [Fact]
    public async Task Totp_secret_is_stored_encrypted()
    {
        var secret = await EnableTotpAsync(_admin);

        using var scope = _factory.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Users
            .Where(u => u.Username == ApiFactory.AdminUsername).Select(u => u.TotpSecretEnc).SingleAsync();
        Assert.StartsWith("v1:", stored);
        Assert.DoesNotContain(Base32.Encode(secret), stored);
        Assert.True(File.Exists(Path.Combine(_factory.DataDirectory, "keys", "field.key")));
    }

    [Fact]
    public async Task Totp_code_cannot_be_replayed_and_challenge_expires()
    {
        var secret = await EnableTotpAsync(_admin);
        var challenge = (await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword)).GetProperty("challengeToken").GetString();
        var code = CurrentCode(secret);
        await _factory.CreateClient().PostOkAsync("/api/v1/auth/totp", new { challengeToken = challenge, code });

        var second = (await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword)).GetProperty("challengeToken").GetString();
        Assert.Equal("INVALID_TOTP", await CodeOf(await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/totp",
            new { challengeToken = second, code }, ApiFactory.Json)));

        _factory.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal("TOTP_CHALLENGE_EXPIRED", await CodeOf(await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/totp",
            new { challengeToken = second, code = CurrentCode(secret) }, ApiFactory.Json)));
    }

    [Fact]
    public async Task Wrong_totp_codes_count_toward_the_lockout()
    {
        await EnableTotpAsync(_admin);
        var challenge = (await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword)).GetProperty("challengeToken").GetString();

        HttpResponseMessage last = null!;
        for (var i = 0; i < 5; i++)
            last = await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/totp", new { challengeToken = challenge, code = "000000" }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.Locked, last.StatusCode);
        Assert.Equal(HttpStatusCode.Locked, (await LoginAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task Disabling_totp_requires_the_password()
    {
        await EnableTotpAsync(_admin);
        var wrong = await _admin.PostAsJsonAsync("/api/v1/auth/totp/disable", new { password = "nope-nope" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        var ok = await _admin.PostAsJsonAsync("/api/v1/auth/totp/disable", new { password = ApiFactory.AdminPassword }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        Assert.Equal("ok", (await LoginOkAsync(ApiFactory.AdminUsername, ApiFactory.AdminPassword)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Passwords_never_reach_the_audit_log()
    {
        await LoginAsync(ApiFactory.AdminUsername, "typo-of-the-password");
        await CreateUserAsync("amy", "temp-pass-1");
        await ActivateAsync("amy");

        using var scope = _factory.Services.CreateScope();
        var all = string.Join("\n", await scope.ServiceProvider.GetRequiredService<SystemDbContext>().AuditLog
            .Select(a => (a.Before ?? "") + (a.After ?? "")).ToListAsync());
        foreach (var secret in new[] { ApiFactory.AdminPassword, "typo-of-the-password", "temp-pass-1", "final-pass-1", "argon2" })
            Assert.DoesNotContain(secret, all);
    }
}
