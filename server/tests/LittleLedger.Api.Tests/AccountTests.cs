using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class AccountTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;

    public async Task InitializeAsync() => _admin = await _factory.CreateAdminClientAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private string Url(string suffix = "") => $"/api/v1/companies/{_factory.CompanyId}/accounts{suffix}";

    private async Task<List<JsonElement>> ListAsync(string query = "") =>
        (await (await _admin.GetAsync(Url(query))).ReadJsonAsync()).EnumerateArray().ToList();

    private async Task ImportAsync(string template = "company") =>
        await _admin.PostOkAsync(Url("/import-template"), new { template });

    private static HttpRequestMessage Put(string url, object body, int version)
    {
        var r = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(body, options: ApiFactory.Json) };
        r.Headers.TryAddWithoutValidation("If-Match", version.ToString());
        return r;
    }

    private static JsonElement ByCode(List<JsonElement> list, string code) => list.Single(a => a.GetProperty("code").GetString() == code);

    // ---------- templates ----------

    [Theory]
    [InlineData("company", ChartTemplate.Company)]
    [InlineData("freelancer", ChartTemplate.Freelancer)]
    public async Task Applying_a_template_gives_exactly_its_chart(string name, ChartTemplate template)
    {
        var result = await _admin.PostOkAsync(Url("/import-template"), new { template = name });
        var expected = ChartTemplates.Get(template);
        Assert.Equal(expected.Count, result.GetProperty("imported").GetInt32());

        var accounts = await ListAsync();
        Assert.Equal(expected.Select(t => t.Code).Order(StringComparer.Ordinal), accounts.Select(a => a.GetProperty("code").GetString()));
        var byId = accounts.ToDictionary(a => a.GetProperty("id").GetGuid());
        foreach (var t in expected)
        {
            var a = ByCode(accounts, t.Code);
            Assert.Equal(t.Name, a.GetProperty("name").GetString());
            Assert.Equal(SnakeCase.Of(t.Category), a.GetProperty("category").GetString());
            Assert.Equal(t.IsPostable, a.GetProperty("isPostable").GetBoolean());
            Assert.Equal(SnakeCase.Of(t.NormalSide), a.GetProperty("normalSide").GetString());
            var parent = a.GetProperty("parentId");
            Assert.Equal(t.ParentCode, parent.ValueKind == JsonValueKind.Null ? null : byId[parent.GetGuid()].GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task Template_can_only_be_applied_to_an_empty_chart()
    {
        await ImportAsync();
        var again = await _admin.PostAsJsonAsync(Url("/import-template"), new { template = "freelancer" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("ACCOUNTS_NOT_EMPTY", (await again.ReadJsonAsync()).GetProperty("code").GetString());

        var unknown = await _admin.PostAsJsonAsync(Url("/import-template"), new { template = "bank" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Postable_filter_returns_only_active_detail_accounts_for_entry()
    {
        await ImportAsync();
        var postable = await ListAsync("?postable=true");
        Assert.NotEmpty(postable);
        Assert.All(postable, a => Assert.True(a.GetProperty("isPostable").GetBoolean()));
        Assert.DoesNotContain(postable, a => a.GetProperty("code").GetString() == "111");
        Assert.Contains(postable, a => a.GetProperty("code").GetString() == "1113");
    }

    [Fact]
    public async Task Each_company_has_its_own_book()
    {
        _factory.Edition = Edition.Pro;
        await ImportAsync();
        var other = (await _admin.PostOkAsync("/api/v1/companies", TestData.Company("別家公司", "04595257"))).GetProperty("id").GetGuid();

        var otherAccounts = await (await _admin.GetAsync($"/api/v1/companies/{other}/accounts")).ReadJsonAsync();
        Assert.Equal(0, otherAccounts.GetArrayLength());
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_factory.DataDirectory, "books"), "*.llbook").Length);
    }

    // ---------- maintenance ----------

    [Fact]
    public async Task Adds_a_detail_account_under_a_header_and_inherits_its_category()
    {
        await ImportAsync();
        var parent = ByCode(await ListAsync(), "111");

        var created = await _admin.PostAsJsonAsync(Url(), new { code = "1114", name = "台新銀行存款", parentId = parent.GetProperty("id").GetGuid() }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var a = await created.ReadJsonAsync();
        Assert.Equal("asset", a.GetProperty("category").GetString());
        Assert.Equal("debit", a.GetProperty("normalSide").GetString());
        Assert.True(a.GetProperty("isPostable").GetBoolean());
    }

    [Fact]
    public async Task Cannot_add_under_a_detail_account_or_duplicate_codes_and_names()
    {
        await ImportAsync();
        var accounts = await ListAsync();
        var detail = ByCode(accounts, "1113");
        var header = ByCode(accounts, "111");

        var underDetail = await _admin.PostAsJsonAsync(Url(), new { code = "11131", name = "子科目", parentId = detail.GetProperty("id").GetGuid() }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, underDetail.StatusCode);
        Assert.Contains("明細科目", (await underDetail.ReadJsonAsync()).GetProperty("errors").GetProperty("parentId")[0].GetString());

        var dupCode = await _admin.PostAsJsonAsync(Url(), new { code = "1113", name = "新科目", parentId = header.GetProperty("id").GetGuid() }, ApiFactory.Json);
        Assert.True((await dupCode.ReadJsonAsync()).GetProperty("errors").TryGetProperty("code", out _));

        var dupName = await _admin.PostAsJsonAsync(Url(), new { code = "1119", name = "銀行存款", parentId = header.GetProperty("id").GetGuid() }, ApiFactory.Json);
        Assert.True((await dupName.ReadJsonAsync()).GetProperty("errors").TryGetProperty("name", out _));

        var wrongCategory = await _admin.PostAsJsonAsync(Url(), new { code = "1119", name = "X", category = "expense", parentId = header.GetProperty("id").GetGuid() }, ApiFactory.Json);
        Assert.True((await wrongCategory.ReadJsonAsync()).GetProperty("errors").TryGetProperty("category", out _));

        var badCode = await _admin.PostAsJsonAsync(Url(), new { code = "11-3", name = "X", category = "asset" }, ApiFactory.Json);
        Assert.True((await badCode.ReadJsonAsync()).GetProperty("errors").TryGetProperty("code", out _));

        var rootWithoutCategory = await _admin.PostAsJsonAsync(Url(), new { code = "9", name = "其他" }, ApiFactory.Json);
        Assert.True((await rootWithoutCategory.ReadJsonAsync()).GetProperty("errors").TryGetProperty("category", out _));
    }

    [Fact]
    public async Task Renames_with_if_match_and_protects_the_tree()
    {
        await ImportAsync();
        var accounts = await ListAsync();
        var bank = ByCode(accounts, "1113");
        var header = ByCode(accounts, "111");

        using var rename = Put(Url($"/{bank.GetProperty("id").GetGuid()}"), new { code = "1113", name = "銀行存款－一銀" }, 1);
        var renamed = await _admin.SendAsync(rename);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal("\"2\"", renamed.Headers.ETag?.Tag);

        using var stale = Put(Url($"/{bank.GetProperty("id").GetGuid()}"), new { code = "1113", name = "X" }, 1);
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.SendAsync(stale)).StatusCode);

        using var headerToDetail = Put(Url($"/{header.GetProperty("id").GetGuid()}"), new { code = "111", name = "現金及約當現金", isPostable = true }, 1);
        var r1 = await _admin.SendAsync(headerToDetail);
        Assert.Equal(HttpStatusCode.BadRequest, r1.StatusCode);
        Assert.True((await r1.ReadJsonAsync()).GetProperty("errors").TryGetProperty("isPostable", out _));

        using var deactivateHeader = Put(Url($"/{header.GetProperty("id").GetGuid()}"), new { code = "111", name = "現金及約當現金", isActive = false }, 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.SendAsync(deactivateHeader)).StatusCode);
    }

    [Fact]
    public async Task Deactivated_accounts_leave_the_entry_list_but_not_the_book()
    {
        await ImportAsync();
        var petty = ByCode(await ListAsync(), "1112");

        using var off = Put(Url($"/{petty.GetProperty("id").GetGuid()}"), new { code = "1112", name = "零用金", isActive = false }, 1);
        Assert.Equal(HttpStatusCode.OK, (await _admin.SendAsync(off)).StatusCode);

        Assert.DoesNotContain(await ListAsync("?postable=true"), a => a.GetProperty("code").GetString() == "1112");
        Assert.DoesNotContain(await ListAsync(), a => a.GetProperty("code").GetString() == "1112");
        Assert.Contains(await ListAsync("?includeInactive=true"), a => a.GetProperty("code").GetString() == "1112");
    }

    [Fact]
    public async Task Changes_are_audited_with_the_company()
    {
        await ImportAsync();
        var parent = ByCode(await ListAsync(), "111");
        await _admin.PostOkAsync(Url(), new { code = "1114", name = "外幣存款", parentId = parent.GetProperty("id").GetGuid() });

        using var scope = _factory.Services.CreateScope();
        var log = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().AuditLog
            .Where(a => a.CompanyId == _factory.CompanyId && (a.Entity == "accounts" || a.Entity == "account")).ToListAsync();
        Assert.Contains(log, a => a.Action == "import_template" && a.After!.Contains("\"count\":"));
        Assert.Contains(log, a => a.Action == "create" && a.After!.Contains("外幣存款"));
    }

    [Fact]
    public async Task Accountant_can_maintain_and_auditor_can_only_read()
    {
        await ImportAsync();
        async Task<HttpClient> SignIn(string username, Guid role)
        {
            var id = (await _admin.PostOkAsync("/api/v1/users", TestData.User(username, "temp-pass-1"))).GetProperty("id").GetGuid();
            await _admin.PutAsJsonAsync($"/api/v1/users/{id}/companies/{_factory.CompanyId}", new { roleId = role }, ApiFactory.Json);
            var first = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username, password = "temp-pass-1" });
            var client = _factory.CreateClient(first.GetProperty("accessToken").GetString()!);
            await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }, ApiFactory.Json);
            return client;
        }
        var accountant = await SignIn("accountant", BuiltInRoles.AccountantId);
        var auditor = await SignIn("auditor", BuiltInRoles.AuditorId);
        var header = ByCode(await ListAsync(), "111").GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Created, (await accountant.PostAsJsonAsync(Url(), new { code = "1114", name = "外幣存款", parentId = header }, ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync(Url())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostAsJsonAsync(Url(), new { code = "1115", name = "X", parentId = header }, ApiFactory.Json)).StatusCode);
    }
}
