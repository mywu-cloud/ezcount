using System.Net;
using System.Net.Http.Headers;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class TaxParamApiTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;

    public async Task InitializeAsync() => _admin = await _factory.CreateAdminClientAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private async Task<HttpResponseMessage> ImportAsync(byte[] file)
    {
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return await _admin.PostAsync("/api/v1/tax-params/packages", content);
    }

    private const string Package2027 = """
        {"packageId":"tw-2027.1","issuedAt":"2026-12-20T00:00:00+08:00","description":"116 年度更新",
         "params":[{"key":"nhi_rate","value":"0.0520","effectiveFrom":"2027-01-01","source":"健保署公告（測試）"},
                   {"key":"vat_rate","value":"0.05","effectiveFrom":"2025-01-01","source":"財政部：加值型營業稅稅率 5%"}]}
        """;

    // ---------- A10 acceptance ----------

    [Fact]
    public async Task Minimum_wage_on_2025_12_31_and_2026_01_01_differ()
    {
        var before = await (await _admin.GetAsync("/api/v1/tax-params/min_wage_monthly?date=2025-12-31")).ReadJsonAsync();
        var after = await (await _admin.GetAsync("/api/v1/tax-params/min_wage_monthly?date=2026-01-01")).ReadJsonAsync();

        Assert.Equal("28590", before.GetProperty("value").GetString());
        Assert.Equal("29500", after.GetProperty("value").GetString());
        Assert.Equal("2026-01-01", after.GetProperty("effectiveFrom").GetString());
        Assert.Equal("2026-12-31", after.GetProperty("effectiveTo").GetString());
        Assert.Contains("勞動部", after.GetProperty("source").GetString());
    }

    [Fact]
    public async Task Lists_the_parameters_in_force_on_a_date()
    {
        // Fake clock: 2026-12-05.
        var today = (await (await _admin.GetAsync("/api/v1/tax-params")).ReadJsonAsync()).EnumerateArray().ToList();
        Assert.Equal("29500", today.Single(p => p.GetProperty("key").GetString() == "min_wage_monthly").GetProperty("value").GetString());
        Assert.Equal("0.05", today.Single(p => p.GetProperty("key").GetString() == "vat_rate").GetProperty("value").GetString());

        var nextYear = (await (await _admin.GetAsync("/api/v1/tax-params?date=2027-01-01")).ReadJsonAsync()).EnumerateArray();
        Assert.Equal("30900", nextYear.Single(p => p.GetProperty("key").GetString() == "min_wage_monthly").GetProperty("value").GetString());

        var history = await (await _admin.GetAsync("/api/v1/tax-params/min_wage_hourly/history")).ReadJsonAsync();
        Assert.Equal(["190", "196", "205"], history.EnumerateArray().Select(p => p.GetProperty("value").GetString()));
    }

    [Fact]
    public async Task Missing_or_unknown_dates_and_keys_are_explained()
    {
        var none = await _admin.GetAsync("/api/v1/tax-params/vat_rate?date=2020-01-01");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.StatusCode);
        Assert.Equal("TAX_PARAM_MISSING", (await none.ReadJsonAsync()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.GetAsync("/api/v1/tax-params?date=115/01/01")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync("/api/v1/tax-params/no_such_key/history")).StatusCode);
    }

    [Fact]
    public async Task Built_in_package_is_installed_once_and_reported_as_the_version()
    {
        var packages = (await (await _admin.GetAsync("/api/v1/tax-params/packages")).ReadJsonAsync()).EnumerateArray().ToList();
        var builtin = Assert.Single(packages);
        Assert.Equal(LittleLedger.Core.TaxParams.BuiltInTaxParams.PackageId, builtin.GetProperty("packageId").GetString());
        Assert.Equal("builtin", builtin.GetProperty("origin").GetString());

        // A restart (new host on the same data folder) does not install it again.
        using var restarted = _factory.WithWebHostBuilder(_ => { });
        restarted.CreateClient();
        using var scope = restarted.Services.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<SystemDbContext>().TaxParamPackages.CountAsync());
    }

    // ---------- update packages ----------

    [Fact]
    public async Task Signed_package_adds_a_period_and_closes_the_previous_one()
    {
        var response = await ImportAsync(ApiFactory.SignPackage(Package2027));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.ReadJsonAsync();
        Assert.Equal(1, result.GetProperty("added").GetInt32());
        Assert.Equal(1, result.GetProperty("closed").GetInt32());
        Assert.Equal(0, result.GetProperty("updated").GetInt32()); // vat_rate row identical → unchanged

        Assert.Equal("0.0517", (await (await _admin.GetAsync("/api/v1/tax-params/nhi_rate?date=2026-12-31")).ReadJsonAsync()).GetProperty("value").GetString());
        Assert.Equal("0.0520", (await (await _admin.GetAsync("/api/v1/tax-params/nhi_rate?date=2027-01-01")).ReadJsonAsync()).GetProperty("value").GetString());

        var packages = (await (await _admin.GetAsync("/api/v1/tax-params/packages")).ReadJsonAsync()).EnumerateArray().ToList();
        Assert.Equal("tw-2027.1", packages[0].GetProperty("packageId").GetString());

        var again = await ImportAsync(ApiFactory.SignPackage(Package2027));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("TAX_PACKAGE_ALREADY_INSTALLED", (await again.ReadJsonAsync()).GetProperty("code").GetString());

        using var scope = _factory.Services.CreateScope();
        var audit = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().AuditLog
            .Where(a => a.Entity == "tax_params" && a.EntityId == "tw-2027.1").SingleAsync();
        Assert.Contains("\"before\":\"\\\"0.0517\\\"\"", audit.After);
        Assert.NotNull(audit.UserId);
    }

    [Fact]
    public async Task Tampered_untrusted_and_conflicting_packages_are_refused()
    {
        var other = new Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters(new Org.BouncyCastle.Security.SecureRandom());
        var forged = await ImportAsync(ApiFactory.SignPackage(Package2027, other));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal("TAX_PACKAGE_SIGNATURE_INVALID", (await forged.ReadJsonAsync()).GetProperty("code").GetString());

        var overlap = await ImportAsync(ApiFactory.SignPackage("""
            {"packageId":"bad-1","issuedAt":"2026-12-20T00:00:00+08:00",
             "params":[{"key":"min_wage_monthly","value":"30000","effectiveFrom":"2026-07-01","source":"x"}]}
            """));
        Assert.Equal(HttpStatusCode.BadRequest, overlap.StatusCode);
        Assert.Equal("TAX_PARAMS_OVERLAP", (await overlap.ReadJsonAsync()).GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await ImportAsync([])).StatusCode);

        // Nothing changed.
        Assert.Equal("29500", (await (await _admin.GetAsync("/api/v1/tax-params/min_wage_monthly?date=2026-08-01")).ReadJsonAsync()).GetProperty("value").GetString());
        Assert.Single((await (await _admin.GetAsync("/api/v1/tax-params/packages")).ReadJsonAsync()).EnumerateArray());
    }

    [Fact]
    public async Task Any_signed_in_user_can_read_parameters()
    {
        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/tax-params")).StatusCode);

        var id = (await _admin.PostOkAsync("/api/v1/users", TestData.User("clerk", "temp-pass-1"))).GetProperty("id").GetGuid();
        var first = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username = "clerk", password = "temp-pass-1" });
        var clerk = _factory.CreateClient(first.GetProperty("accessToken").GetString()!);
        await clerk.PostAsync("/api/v1/auth/change-password",
            System.Net.Http.Json.JsonContent.Create(new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }));
        Assert.Equal(HttpStatusCode.OK, (await clerk.GetAsync("/api/v1/tax-params/vat_rate")).StatusCode);
        Assert.NotEqual(Guid.Empty, id);
    }
}
