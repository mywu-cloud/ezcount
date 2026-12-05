using System.Net;
using System.Net.Http.Json;
using LittleLedger.Core.Domain;

namespace LittleLedger.Api.Tests;

public class CompanyTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync() => _client = await _factory.CreateAdminClientAsync(withCompany: false);

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Creates_a_company_as_trial_edition()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/companies", TestData.Company(), ApiFactory.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("\"1\"", response.Headers.ETag?.Tag);
        var body = await response.ReadJsonAsync();
        Assert.Equal("小帳房測試有限公司", body.GetProperty("name").GetString());
        Assert.Equal("trial", body.GetProperty("edition").GetString());
        Assert.Equal("general_401", body.GetProperty("vatType").GetString());
        Assert.Equal(response.Headers.Location!.ToString(), $"/api/v1/companies/{body.GetProperty("id").GetGuid()}");
        Assert.False(body.TryGetProperty("dbLocation", out _));

        var list = await (await _client.GetAsync("/api/v1/companies")).ReadJsonAsync();
        Assert.Equal(1, list.GetArrayLength());
    }

    [Fact]
    public async Task Creator_becomes_the_company_administrator()
    {
        var company = await _client.PostOkAsync("/api/v1/companies", TestData.Company());

        var users = await (await _client.GetAsync("/api/v1/users")).ReadJsonAsync();
        var admin = users.EnumerateArray().Single(u => u.GetProperty("username").GetString() == ApiFactory.AdminUsername);
        var assignment = admin.GetProperty("companies").EnumerateArray().Single();
        Assert.Equal(company.GetProperty("id").GetGuid(), assignment.GetProperty("companyId").GetGuid());
        Assert.Equal(LittleLedger.Core.Security.BuiltInRoles.AdministratorId, assignment.GetProperty("roleId").GetGuid());
    }

    [Fact]
    public async Task Requires_sign_in()
    {
        var anonymous = _factory.CreateClient();
        var response = await anonymous.PostAsJsonAsync("/api/v1/companies", TestData.Company(), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("UNAUTHENTICATED", (await response.ReadJsonAsync()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/companies")).StatusCode);
    }

    [Fact]
    public async Task Trial_rejects_a_second_company_with_402()
    {
        await _client.PostOkAsync("/api/v1/companies", TestData.Company());

        var response = await _client.PostAsJsonAsync("/api/v1/companies", TestData.Company("第二家公司", "04595257"), ApiFactory.Json);

        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.ReadJsonAsync();
        Assert.Equal("TRIAL_COMPANY_LIMIT", problem.GetProperty("code").GetString());
        Assert.Equal(1, problem.GetProperty("used").GetInt32());
        Assert.Equal(1, problem.GetProperty("limit").GetInt32());
        Assert.Contains("授權序號", problem.GetProperty("detail").GetString());
        Assert.Equal(1, (await (await _client.GetAsync("/api/v1/companies")).ReadJsonAsync()).GetArrayLength());
    }

    [Fact]
    public async Task Licensed_edition_can_create_more_companies()
    {
        _factory.Edition = Edition.Pro;
        await _client.PostOkAsync("/api/v1/companies", TestData.Company());
        var second = await _client.PostOkAsync("/api/v1/companies", TestData.Company("第二家公司", "04595257"));
        Assert.Equal("pro", second.GetProperty("edition").GetString());
    }

    [Fact]
    public async Task Concurrent_requests_cannot_exceed_the_trial_company_limit()
    {
        var token = _client.DefaultRequestHeaders.Authorization!.Parameter!;
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            _factory.CreateClient(token).PostAsJsonAsync("/api/v1/companies", TestData.Company($"公司 {i}"), ApiFactory.Json)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.Equal(HttpStatusCode.PaymentRequired, r.StatusCode));
    }

    [Fact]
    public async Task Seven_digit_tax_id_gets_a_specific_message()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/companies", TestData.Company(taxId: "2209913"), ApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.ReadJsonAsync();
        Assert.Equal("VALIDATION_FAILED", problem.GetProperty("code").GetString());
        Assert.Equal("統一編號必須是 8 位數字，請確認是否少打或多打。",
            problem.GetProperty("errors").GetProperty("taxId")[0].GetString());
    }

    [Fact]
    public async Task Rejects_bad_checksum_and_missing_fields()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/companies", new
        {
            name = "",
            taxId = "22099132",
            orgType = "company",
            vatType = "general_401",
            fiscalStartMonth = 13,
            startPeriod = "2026/01",
        }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.ReadJsonAsync()).GetProperty("errors");
        Assert.Contains("檢查碼", errors.GetProperty("taxId")[0].GetString());
        foreach (var field in new[] { "name", "shortName", "fiscalStartMonth", "startPeriod" })
            Assert.True(errors.TryGetProperty(field, out _), field);
    }

    [Fact]
    public async Task Freelancer_may_omit_the_tax_id_but_a_company_may_not()
    {
        var freelancer = new
        {
            name = "王小明工作室", shortName = "小明", orgType = "individual", vatType = "exempt", startPeriod = "2026-01",
        };
        await _client.PostOkAsync("/api/v1/companies", freelancer);

        using var other = new ApiFactory();
        var response = await (await other.CreateAdminClientAsync(withCompany: false)).PostAsJsonAsync("/api/v1/companies", TestData.Company(taxId: null), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.ReadJsonAsync()).GetProperty("errors").TryGetProperty("taxId", out _));
    }

    [Fact]
    public async Task Unknown_enum_value_is_a_validation_error()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/companies", new
        {
            name = "A", shortName = "A", taxId = "22099131", orgType = "corporation", vatType = "general_401", startPeriod = "2026-01",
        }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.ReadJsonAsync();
        Assert.Equal("VALIDATION_FAILED", problem.GetProperty("code").GetString());
        Assert.Contains("company", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Update_requires_matching_if_match()
    {
        var created = await _client.PostOkAsync("/api/v1/companies", TestData.Company());
        var url = $"/api/v1/companies/{created.GetProperty("id").GetGuid()}";
        var changed = TestData.Company("改名後公司");

        var missing = await _client.PutAsJsonAsync(url, changed, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);

        using var ok = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(changed, options: ApiFactory.Json) };
        ok.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        var okResponse = await _client.SendAsync(ok);
        Assert.Equal(HttpStatusCode.OK, okResponse.StatusCode);
        Assert.Equal("\"2\"", okResponse.Headers.ETag?.Tag);
        Assert.Equal("改名後公司", (await okResponse.ReadJsonAsync()).GetProperty("name").GetString());

        using var stale = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(changed, options: ApiFactory.Json) };
        stale.Headers.TryAddWithoutValidation("If-Match", "1");
        var staleResponse = await _client.SendAsync(stale);
        Assert.Equal(HttpStatusCode.Conflict, staleResponse.StatusCode);
        Assert.Equal("VERSION_CONFLICT", (await staleResponse.ReadJsonAsync()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Unknown_company_is_404()
    {
        await _client.PostOkAsync("/api/v1/companies", TestData.Company()); // admin now holds system.view
        var response = await _client.GetAsync($"/api/v1/companies/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("NOT_FOUND", (await response.ReadJsonAsync()).GetProperty("code").GetString());
    }
}
