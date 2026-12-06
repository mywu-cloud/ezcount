using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace LittleLedger.Api.Tests;

/// <summary>T2 授權檔與升級 — 01-product-and-trial.md 試用版的驗收條件 8 and 9.</summary>
public class LicenseTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new() { RealLicensing = true };
    private HttpClient _admin = null!;
    private Dictionary<string, Guid> _acct = null!;
    private Guid Cid => _factory.CompanyId;

    public async Task InitializeAsync()
    {
        _admin = await _factory.CreateAdminClientAsync();
        await _admin.PostOkAsync(C("/accounts/import-template"), new { template = "company" });
        _acct = (await (await _admin.GetAsync(C("/accounts"))).ReadJsonAsync()).EnumerateArray()
            .ToDictionary(a => a.GetProperty("code").GetString()!, a => a.GetProperty("id").GetGuid());
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private string C(string suffix) => $"/api/v1/companies/{Cid}{suffix}";

    private static object Payload(string edition = "business", int seats = 5, int books = 2, string? expiresAt = null) => new
    {
        licenseId = "LL-2026-000123", edition, licensee = "小帳房測試有限公司", taxId = "22099131", seats, books,
        issuedAt = "2026-12-01T00:00:00+08:00", expiresAt, updatesUntil = "2027-12-31",
    };

    private Task<HttpResponseMessage> ActivateAsync(byte[] file, HttpClient? client = null)
    {
        var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", "license.lllic");
        return (client ?? _admin).PostAsync("/api/v1/license/activate", form);
    }

    private Task<HttpResponseMessage> CreateEntryAsync() => _admin.PostAsJsonAsync(C("/journal-entries"), new
    {
        entryDate = "2026-12-05", entryType = "payment",
        lines = new object[] { new { accountId = _acct["6252"], debit = "100" }, new { accountId = _acct["1111"], credit = "100" } },
    }, ApiFactory.Json);

    private async Task<JsonElement> LicenseAsync() => await (await _admin.GetAsync("/api/v1/license")).ReadJsonAsync();

    private static async Task<string?> CodeOf(HttpResponseMessage r) => (await r.ReadJsonAsync()).GetProperty("code").GetString();

    private async Task<List<string>> AuditActionsAsync() =>
        (await (await _admin.GetAsync("/api/v1/audit-log?entity=license")).ReadJsonAsync()).GetProperty("items").EnumerateArray()
        .Select(i => i.GetProperty("action").GetString()!).ToList();

    [Fact]
    public async Task Without_a_licence_the_installation_is_the_trial()
    {
        var s = await LicenseAsync();
        Assert.Equal(("trial", false), (s.GetProperty("edition").GetString(), s.GetProperty("licensed").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, s.GetProperty("problem").ValueKind);
    }

    // 8. 匯入有效授權檔後，第 21 筆可建立，原有資料不變。
    [Fact]
    public async Task Criterion8_a_valid_licence_lifts_the_limit_and_keeps_the_data()
    {
        for (var i = 0; i < 20; i++) Assert.Equal(HttpStatusCode.Created, (await CreateEntryAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await CreateEntryAsync()).StatusCode);
        var before = (await _admin.GetStringAsync(C("/journal-entries")));

        var activated = await ActivateAsync(ApiFactory.SignLicense(Payload()));
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
        var s = await activated.ReadJsonAsync();
        Assert.Equal(("business", true, "小帳房測試有限公司"), (s.GetProperty("edition").GetString(), s.GetProperty("licensed").GetBoolean(), s.GetProperty("licensee").GetString()));
        Assert.Equal((5, 2), (s.GetProperty("seats").GetInt32(), s.GetProperty("books").GetInt32()));

        // The existing 20 are untouched; the 21st goes in.
        Assert.Equal(before, await _admin.GetStringAsync(C("/journal-entries")));
        Assert.Equal(HttpStatusCode.Created, (await CreateEntryAsync()).StatusCode);
        var trial = await (await _admin.GetAsync(C("/trial-status"))).ReadJsonAsync();
        Assert.Equal(("business", 21), (trial.GetProperty("edition").GetString(), trial.GetProperty("used").GetInt32()));
        Assert.Equal(JsonValueKind.Null, trial.GetProperty("limit").ValueKind);
        Assert.Contains("license_activated", await AuditActionsAsync());
        Assert.True(File.Exists(Path.Combine(_factory.DataDirectory, "license.lllic")));
    }

    // 9. 竄改授權檔任一位元組，系統回到試用版並記錄稽核日誌。
    [Theory]
    [InlineData("signature")]
    [InlineData("payload")]
    [InlineData("first")]
    public async Task Criterion9_a_changed_byte_falls_back_to_the_trial_and_is_audited(string where)
    {
        var file = ApiFactory.SignLicense(Payload());
        Assert.Equal(HttpStatusCode.OK, (await ActivateAsync(file)).StatusCode);
        Assert.Equal("business", (await LicenseAsync()).GetProperty("edition").GetString());

        var path = Path.Combine(_factory.DataDirectory, "license.lllic");
        var bytes = await File.ReadAllBytesAsync(path);
        var text = Encoding.UTF8.GetString(bytes);
        var index = where switch
        {
            "first" => 0,
            _ => text.IndexOf($"\"{where}\":\"", StringComparison.Ordinal) + where.Length + 10,
        };
        bytes[index] = bytes[index] == (byte)'A' ? (byte)'B' : (byte)'A';
        await File.WriteAllBytesAsync(path, bytes);

        var s = await LicenseAsync();
        Assert.Equal(("trial", false), (s.GetProperty("edition").GetString(), s.GetProperty("licensed").GetBoolean()));
        Assert.StartsWith("LICENSE_", s.GetProperty("problem").GetString());
        var trial = await (await _admin.GetAsync(C("/trial-status"))).ReadJsonAsync();
        Assert.Equal(20, trial.GetProperty("limit").GetInt32());

        // The audit entry is written by a background writer, outside the request's transaction.
        for (var i = 0; i < 50 && !(await AuditActionsAsync()).Contains("license_invalid"); i++) await Task.Delay(100);
        Assert.Contains("license_invalid", await AuditActionsAsync());
        var verify = await (await _admin.GetAsync("/api/v1/audit-log/verify")).ReadJsonAsync();
        Assert.True(verify.GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Unusable_licence_files_are_refused_and_nothing_is_installed()
    {
        var other = new Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters(new Org.BouncyCastle.Security.SecureRandom());
        var forged = await ActivateAsync(ApiFactory.SignLicense(Payload(), other));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "LICENSE_SIGNATURE_INVALID"), (forged.StatusCode, await CodeOf(forged)));
        Assert.Equal("LICENSE_INVALID", await CodeOf(await ActivateAsync("not a licence"u8.ToArray())));
        Assert.Equal("LICENSE_INVALID", await CodeOf(await ActivateAsync(ApiFactory.SignLicense(Payload(edition: "trial")))));
        Assert.Equal("LICENSE_EXPIRED", await CodeOf(await ActivateAsync(ApiFactory.SignLicense(Payload(expiresAt: "2026-06-30")))));

        await _admin.PostOkAsync("/api/v1/users", TestData.User("mei", "temp-pass-1"));
        var small = await ActivateAsync(ApiFactory.SignLicense(Payload(seats: 1)));
        Assert.Equal("LICENSE_TOO_SMALL", await CodeOf(small));

        Assert.False(File.Exists(Path.Combine(_factory.DataDirectory, "license.lllic")));
        Assert.Equal("trial", (await LicenseAsync()).GetProperty("edition").GetString());
    }

    [Fact]
    public async Task Seats_and_books_of_the_licence_are_enforced()
    {
        Assert.Equal(HttpStatusCode.OK, (await ActivateAsync(ApiFactory.SignLicense(Payload(seats: 2, books: 1)))).StatusCode);
        await _admin.PostOkAsync("/api/v1/users", TestData.User("mei", "temp-pass-1"));
        var third = await _admin.PostAsJsonAsync("/api/v1/users", TestData.User("kai", "temp-pass-1"), ApiFactory.Json);
        Assert.Equal((HttpStatusCode.PaymentRequired, "LICENSE_SEAT_LIMIT"), (third.StatusCode, await CodeOf(third)));
        var company = await _admin.PostAsJsonAsync("/api/v1/companies", TestData.Company("第二家公司", "04595257"), ApiFactory.Json);
        Assert.Equal((HttpStatusCode.PaymentRequired, "LICENSE_BOOK_LIMIT"), (company.StatusCode, await CodeOf(company)));
    }

    [Fact]
    public async Task An_expired_subscription_returns_to_the_trial_limits()
    {
        Assert.Equal(HttpStatusCode.OK, (await ActivateAsync(ApiFactory.SignLicense(Payload(expiresAt: "2026-12-31")))).StatusCode);
        _factory.Clock.SetUtcNow(new DateTimeOffset(2027, 1, 2, 1, 0, 0, TimeSpan.Zero));
        var signedIn = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login",
            new { username = ApiFactory.AdminUsername, password = ApiFactory.AdminPassword });
        _admin.DefaultRequestHeaders.Authorization = new("Bearer", signedIn.GetProperty("accessToken").GetString());

        var s = await LicenseAsync();
        Assert.Equal(("trial", "LICENSE_EXPIRED", "2026-12-31"),
            (s.GetProperty("edition").GetString(), s.GetProperty("problem").GetString(), s.GetProperty("expiresAt").GetString()));
    }

    [Fact]
    public async Task Only_administrators_activate()
    {
        await _admin.PostOkAsync("/api/v1/users", TestData.User("mei", "temp-pass-1"));
        var mei = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username = "mei", password = "temp-pass-1" });
        var client = _factory.CreateClient(mei.GetProperty("accessToken").GetString()!);
        await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Forbidden, (await ActivateAsync(ApiFactory.SignLicense(Payload()), client)).StatusCode);
    }

    [Fact]
    public void Only_debug_builds_trust_a_development_key_from_settings()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Licensing:DevelopmentPublicKey"] = "dev-x:" + Convert.ToBase64String(new byte[32]) })
            .Build();
        var keys = new LittleLedger.Api.Features.Licensing.ProductionLicenseTrust(config).Keys;
#if DEBUG
        Assert.True(keys.ContainsKey("dev-x"));
#else
        Assert.False(keys.ContainsKey("dev-x"));
#endif
    }
}
