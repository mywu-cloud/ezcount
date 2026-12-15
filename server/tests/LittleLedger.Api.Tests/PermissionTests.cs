using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleLedger.Api.Security;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class PermissionTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;

    public async Task InitializeAsync() => _admin = await _factory.CreateAdminClientAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    // ---------- helpers ----------

    private async Task<(Guid Id, HttpClient Client)> SignedInUserAsync(string username, Guid? roleId, ApiFactory? factory = null, HttpClient? admin = null, Guid? companyId = null)
    {
        factory ??= _factory;
        admin ??= _admin;
        var id = (await admin.PostOkAsync("/api/v1/users", TestData.User(username, "temp-pass-1"))).GetProperty("id").GetGuid();
        if (roleId is not null)
        {
            var assign = await admin.PutAsJsonAsync($"/api/v1/users/{id}/companies/{companyId ?? factory.CompanyId}",
                new { roleId }, ApiFactory.Json);
            Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
        }
        var first = await factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username, password = "temp-pass-1" });
        var client = factory.CreateClient(first.GetProperty("accessToken").GetString()!);
        var change = await client.PostAsJsonAsync("/api/v1/auth/change-password",
            new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        return (id, client);
    }

    private static HttpRequestMessage Put(string url, object body, int? version = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(body, options: ApiFactory.Json) };
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", version.ToString());
        return request;
    }

    private static async Task<string?> CodeOf(HttpResponseMessage r) => (await r.ReadJsonAsync()).GetProperty("code").GetString();

    private IEnumerable<RouteEndpoint> ApiEndpoints() =>
        _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/", StringComparison.Ordinal));

    private static string Key(RouteEndpoint e) =>
        $"{e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {e.RoutePattern.RawText!.TrimEnd('/')}";

    // ---------- every endpoint declares who may call it ----------

    [Fact]
    public void Every_endpoint_is_anonymous_signed_in_only_or_needs_a_permission()
    {
        var unannotated = ApiEndpoints().Where(e =>
                e.Metadata.GetMetadata<IAllowAnonymous>() is null &&
                e.Metadata.GetMetadata<PermissionRequirement>() is null &&
                e.Metadata.GetMetadata<SignedInOnlyAttribute>() is null)
            .Select(Key).ToList();
        Assert.Empty(unannotated);
    }

    /// <summary>Every permission-protected endpoint, with a request that is otherwise valid.</summary>
    public static TheoryData<string, string> ProtectedEndpoints => new()
    {
        { "GET", "/api/v1/companies/{cid:guid}/journal-entries" },
        { "GET", "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}" },
        { "POST", "/api/v1/companies/{cid:guid}/journal-entries" },
        { "PUT", "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}" },
        { "DELETE", "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}" },
        { "POST", "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}/submit" },
        { "POST", "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}/return" },
        { "POST", "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}/approve" },
        { "POST", "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}/post" },
        { "POST", "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}/void" },
        { "GET", "/api/v1/companies/{cid:guid}/journal-templates" },
        { "POST", "/api/v1/companies/{cid:guid}/journal-templates" },
        { "DELETE", "/api/v1/companies/{cid:guid}/journal-templates/{id:guid}" },
        { "GET", "/api/v1/companies/{cid:guid}/quick-entries/setup" },
        { "GET", "/api/v1/companies/{cid:guid}/bank-accounts" },
        { "GET", "/api/v1/companies/{cid:guid}/bank-accounts/{id:guid}" },
        { "POST", "/api/v1/companies/{cid:guid}/bank-accounts" },
        { "PUT", "/api/v1/companies/{cid:guid}/bank-accounts/{id:guid}" },
        { "POST", "/api/v1/companies/{cid:guid}/bank-accounts/{id:guid}/statements" },
        { "GET", "/api/v1/companies/{cid:guid}/bank-accounts/{id:guid}/statement-lines" },
        { "POST", "/api/v1/companies/{cid:guid}/bank-accounts/{id:guid}/match" },
        { "POST", "/api/v1/companies/{cid:guid}/bank-accounts/{id:guid}/statement-lines/{lid:guid}/match" },
        { "DELETE", "/api/v1/companies/{cid:guid}/bank-accounts/{id:guid}/statement-lines/{lid:guid}/match" },
        { "POST", "/api/v1/companies/{cid:guid}/withholdings/calculate" },
        { "GET", "/api/v1/companies/{cid:guid}/withholdings" },
        { "POST", "/api/v1/companies/{cid:guid}/withholdings" },
        { "DELETE", "/api/v1/companies/{cid:guid}/withholdings/{id:guid}" },
        { "POST", "/api/v1/companies/{cid:guid}/withholdings/{id:guid}/void" },
        { "GET", "/api/v1/companies/{cid:guid}/withholdings/summary" },
        { "GET", "/api/v1/companies/{cid:guid}/withholdings/codes" },
        { "PUT", "/api/v1/companies/{cid:guid}/withholdings/{id:guid}/filing-info" },
        { "POST", "/api/v1/companies/{cid:guid}/withholdings/media-file" },
        { "GET", "/api/v1/companies/{cid:guid}/periods" },
        { "GET", "/api/v1/companies/{cid:guid}/reports/{name}" },
        { "GET", "/api/v1/companies/{cid:guid}/dashboard" },
        { "GET", "/api/v1/license" },
        { "POST", "/api/v1/license/activate" },
        { "GET", "/api/v1/companies/{cid:guid}/receipts/{id:guid}/attachments" },
        { "POST", "/api/v1/companies/{cid:guid}/receipts/{id:guid}/attachments" },
        { "GET", "/api/v1/companies/{cid:guid}/receipts/{id:guid}/attachments/{aid:guid}" },
        { "GET", "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}/attachments" },
        { "POST", "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}/attachments" },
        { "GET", "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}/attachments/{aid:guid}" },
        { "POST", "/api/v1/companies/{cid:guid}/periods/{ym}/close" },
        { "POST", "/api/v1/companies/{cid:guid}/periods/{ym}/reopen" },
        { "GET", "/api/v1/companies/{cid:guid}/partners" },
        { "POST", "/api/v1/companies/{cid:guid}/partners" },
        { "PUT", "/api/v1/companies/{cid:guid}/partners/{id:guid}" },
        { "GET", "/api/v1/companies/{cid:guid}/receivables" },
        { "GET", "/api/v1/companies/{cid:guid}/receivables/aging" },
        { "GET", "/api/v1/companies/{cid:guid}/receipts" },
        { "GET", "/api/v1/companies/{cid:guid}/receipts/{id:guid}" },
        { "POST", "/api/v1/companies/{cid:guid}/receipts" },
        { "PUT", "/api/v1/companies/{cid:guid}/receipts/{id:guid}" },
        { "DELETE", "/api/v1/companies/{cid:guid}/receipts/{id:guid}" },
        { "POST", "/api/v1/companies/{cid:guid}/receipts/{id:guid}/lock" },
        { "DELETE", "/api/v1/companies/{cid:guid}/receipts/{id:guid}/lock" },
        { "POST", "/api/v1/companies/{cid:guid}/receipts/{id:guid}/submit" },
        { "POST", "/api/v1/companies/{cid:guid}/receipts/{id:guid}/return" },
        { "POST", "/api/v1/companies/{cid:guid}/receipts/{id:guid}/approve" },
        { "POST", "/api/v1/companies/{cid:guid}/receipts/{id:guid}/post" },
        { "POST", "/api/v1/companies/{cid:guid}/receipts/{id:guid}/void" },
        { "GET", "/api/v1/companies/{cid:guid}/quick-entries" },
        { "GET", "/api/v1/companies/{cid:guid}/quick-entries/{id:guid}" },
        { "POST", "/api/v1/companies/{cid:guid}/quick-entries" },
        { "DELETE", "/api/v1/companies/{cid:guid}/quick-entries/{id:guid}" },
        { "POST", "/api/v1/companies/{cid:guid}/quick-entries/{id:guid}/void" },
        { "POST", "/api/v1/companies/{cid:guid}/quick-entries/{id:guid}/attachments" },
        { "GET", "/api/v1/companies/{cid:guid}/quick-entries/{id:guid}/attachments/{aid:guid}" },
        { "GET", "/api/v1/companies/{cid:guid}/accounts" },
        { "POST", "/api/v1/companies/{cid:guid}/accounts" },
        { "PUT", "/api/v1/companies/{cid:guid}/accounts/{id:guid}" },
        { "POST", "/api/v1/companies/{cid:guid}/accounts/import-template" },
        { "GET", "/api/v1/companies/{cid:guid}/backup-settings" },
        { "PUT", "/api/v1/companies/{cid:guid}/backup-settings" },
        { "GET", "/api/v1/companies/{cid:guid}/backups" },
        { "POST", "/api/v1/companies/{cid:guid}/backups" },
        { "GET", "/api/v1/companies/{cid:guid}/backups/{id:guid}/file" },
        { "POST", "/api/v1/companies/{cid:guid}/backups/import" },
        { "POST", "/api/v1/companies/{cid:guid}/backups/{id:guid}/restore-sandbox" },
        { "POST", "/api/v1/companies/{cid:guid}/backups/{id:guid}/restore" },
        { "POST", "/api/v1/tax-params/packages" },
        { "GET", "/api/v1/audit-log" },
        { "GET", "/api/v1/audit-log/verify" },
        { "POST", "/api/v1/companies" },
        { "POST", "/api/v1/companies/import" },
        { "PUT", "/api/v1/companies/{cid:guid}" },
        { "GET", "/api/v1/users" },
        { "POST", "/api/v1/users" },
        { "GET", "/api/v1/users/{id:guid}" },
        { "PUT", "/api/v1/users/{id:guid}" },
        { "PUT", "/api/v1/users/{id:guid}/companies/{cid:guid}" },
        { "POST", "/api/v1/users/{id:guid}/reset-password" },
        { "POST", "/api/v1/users/{id:guid}/unlock" },
        { "GET", "/api/v1/roles" },
        { "POST", "/api/v1/roles" },
        { "PUT", "/api/v1/roles/{id:guid}/permissions" },
    };

    [Fact]
    public void The_403_list_covers_every_protected_endpoint()
    {
        var expected = ProtectedEndpoints.Select(row => $"{row[0]} {row[1]}").ToHashSet();
        var actual = ApiEndpoints().Where(e => e.Metadata.GetMetadata<PermissionRequirement>() is not null).Select(Key).ToHashSet();
        Assert.Equal(expected.Order(), actual.Order());
    }

    [Theory]
    [MemberData(nameof(ProtectedEndpoints))]
    public async Task Users_without_the_permission_get_403(string method, string template)
    {
        var requirement = ApiEndpoints().Single(e => Key(e) == $"{method} {template}").Metadata.GetMetadata<PermissionRequirement>()!;
        // 會計人員 lacks system permissions; 業務／門市 lacks general-ledger and cashbook permissions.
        var isLedger = requirement.Module is Modules.GeneralLedger or Modules.Cashbook or Modules.Sales or Modules.Report;
        // 人資 has no sales permissions at all (會計人員 may view sales); every built-in role may view
        // reports, so report endpoints are checked with a custom role that has no permissions.
        var role = requirement.Module switch
        {
            Modules.GeneralLedger or Modules.Cashbook => BuiltInRoles.SalesId,
            Modules.Sales => BuiltInRoles.HumanResourcesId,
            Modules.Report => (await _admin.PostOkAsync("/api/v1/roles", new { name = "無權限", permissions = Array.Empty<object>() })).GetProperty("id").GetGuid(),
            _ => BuiltInRoles.AccountantId,
        };
        var (clerkId, clerk) = await SignedInUserAsync("clerk", role);
        var url = template
            .Replace("{cid:guid}", _factory.CompanyId.ToString())
            .Replace("{aid:guid}", Guid.NewGuid().ToString())
            .Replace("{lid:guid}", Guid.NewGuid().ToString())
            .Replace("{ym}", "2026-11")
            .Replace("{name}", "trial-balance")
            .Replace("{id:guid}", template.Contains("/roles/") || template.Contains("/backups/") || isLedger ? Guid.NewGuid().ToString() : clerkId.ToString());
        object body = template switch
        {
            "/api/v1/companies" or "/api/v1/companies/{cid:guid}" => TestData.Company("另一家", "04595257"),
            "/api/v1/users" => TestData.User("someone"),
            "/api/v1/users/{id:guid}" => new { displayName = "x", status = "active" },
            "/api/v1/users/{id:guid}/companies/{cid:guid}" => new { roleId = BuiltInRoles.AdministratorId },
            "/api/v1/users/{id:guid}/reset-password" => new { temporaryPassword = "new-temp-pass" },
            "/api/v1/roles" => new { name = "我的角色", permissions = Array.Empty<object>() },
            "/api/v1/roles/{id:guid}/permissions" => new { permissions = Array.Empty<object>() },
            "/api/v1/companies/{cid:guid}/accounts" => new { code = "1119", name = "測試", category = "asset" },
            "/api/v1/companies/{cid:guid}/accounts/{id:guid}" => new { code = "1119", name = "測試" },
            "/api/v1/companies/{cid:guid}/journal-entries" or "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}" =>
                new { entryDate = "2026-12-05", entryType = "transfer", lines = Array.Empty<object>() },
            "/api/v1/companies/{cid:guid}/journal-entries/{id:guid}/void" => new { reason = "測試" },
            "/api/v1/companies/{cid:guid}/accounts/import-template" => new { template = "company" },
            "/api/v1/companies/{cid:guid}/backup-settings" => new { password = "backup-pass-1" },
            "/api/v1/companies/{cid:guid}/backups/{id:guid}/restore" => new { confirm = true },
            "/api/v1/tax-params/packages" => new { keyId = "x", payload = "", signature = "" },
            _ => new { },
        };
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method != "GET") request.Content = JsonContent.Create(body, options: ApiFactory.Json);
        request.Headers.TryAddWithoutValidation("If-Match", "1");

        var response = await clerk.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await response.ReadJsonAsync();
        Assert.Equal("FORBIDDEN", problem.GetProperty("code").GetString());
        var permission = requirement.ToString();
        var label = $"{Modules.DisplayName(requirement.Module)}－{Modules.DisplayName(requirement.Action)}";
        Assert.Equal(permission, problem.GetProperty("permission").GetString());
        Assert.Contains(label, problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Signed_in_only_endpoints_still_hide_other_companies()
    {
        _factory.Edition = Edition.Pro;
        var other = (await _admin.PostOkAsync("/api/v1/companies", TestData.Company("別家公司", "04595257"))).GetProperty("id").GetGuid();
        var (_, clerk) = await SignedInUserAsync("clerk", BuiltInRoles.AccountantId);

        var list = await (await clerk.GetAsync("/api/v1/companies")).ReadJsonAsync();
        Assert.Equal([_factory.CompanyId], list.EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));
        Assert.Equal(HttpStatusCode.OK, (await clerk.GetAsync($"/api/v1/companies/{_factory.CompanyId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.GetAsync($"/api/v1/companies/{other}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.GetAsync($"/api/v1/companies/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Company_scoped_permission_does_not_leak_to_another_company()
    {
        _factory.Edition = Edition.Pro;
        var (bossId, boss) = await SignedInUserAsync("boss", roleId: null);
        // boss creates company B and becomes its administrator; boss has no role in company A.
        var b = (await _admin.PutAsJsonAsync($"/api/v1/users/{bossId}/companies/{_factory.CompanyId}",
            new { roleId = BuiltInRoles.AuditorId }, ApiFactory.Json)).StatusCode;
        Assert.Equal(HttpStatusCode.OK, b);
        var companyB = (await _admin.PostOkAsync("/api/v1/companies", TestData.Company("B 公司", "04595257"))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await _admin.PutAsJsonAsync($"/api/v1/users/{bossId}/companies/{companyB}",
            new { roleId = BuiltInRoles.AdministratorId }, ApiFactory.Json)).StatusCode);

        // In A boss is only an auditor: cannot edit A or assign roles in A.
        using var editA = Put($"/api/v1/companies/{_factory.CompanyId}", TestData.Company("改名"), 1);
        Assert.Equal(HttpStatusCode.Forbidden, (await boss.SendAsync(editA)).StatusCode);
        var (clerkId, _) = await SignedInUserAsync("clerk", roleId: null);
        Assert.Equal(HttpStatusCode.Forbidden, (await boss.PutAsJsonAsync($"/api/v1/users/{clerkId}/companies/{_factory.CompanyId}",
            new { roleId = BuiltInRoles.AdministratorId }, ApiFactory.Json)).StatusCode);

        // In B boss is the administrator.
        Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync($"/api/v1/users/{clerkId}/companies/{companyB}",
            new { roleId = BuiltInRoles.AccountantId }, ApiFactory.Json)).StatusCode);
    }

    [Fact]
    public async Task Auditor_can_see_every_company_but_cannot_manage_users()
    {
        var (_, auditor) = await SignedInUserAsync("auditor", BuiltInRoles.AuditorId);

        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync("/api/v1/companies")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.GetAsync("/api/v1/users")).StatusCode);
    }

    [Fact]
    public async Task Creating_a_company_needs_system_update_once_one_exists()
    {
        var (_, clerk) = await SignedInUserAsync("clerk", roleId: null);
        _factory.Edition = Edition.Pro;
        var response = await clerk.PostAsJsonAsync("/api/v1/companies", TestData.Company("偷建的公司", "04595257"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---------- custom roles and the permission matrix ----------

    [Fact]
    public async Task Custom_role_permissions_take_effect_immediately()
    {
        var role = await _admin.PostOkAsync("/api/v1/roles", new
        {
            name = "人事主管",
            description = "管理使用者",
            permissions = new[] { new { module = "system", action = "update" }, new { module = "payroll", action = "view" } },
        });
        var roleId = role.GetProperty("id").GetGuid();
        Assert.False(role.GetProperty("isBuiltin").GetBoolean());
        Assert.Equal(2, role.GetProperty("permissions").GetArrayLength());

        var (_, hr) = await SignedInUserAsync("hrboss", roleId);
        Assert.Equal(HttpStatusCode.OK, (await hr.GetAsync("/api/v1/users")).StatusCode);

        using var revoke = Put($"/api/v1/roles/{roleId}/permissions", new { permissions = new[] { new { module = "payroll", action = "view" } } }, 1);
        var updated = await _admin.SendAsync(revoke);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("\"2\"", updated.Headers.ETag?.Tag);

        Assert.Equal(HttpStatusCode.Forbidden, (await hr.GetAsync("/api/v1/users")).StatusCode);
    }

    [Fact]
    public async Task Role_validation()
    {
        var bad = await _admin.PostAsJsonAsync("/api/v1/roles",
            new { name = "", permissions = new[] { new { module = "hr", action = "view" } } }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var errors = (await bad.ReadJsonAsync()).GetProperty("errors");
        Assert.True(errors.TryGetProperty("name", out _));
        Assert.Contains("hr", errors.GetProperty("permissions")[0].GetString());

        var badAction = await _admin.PostAsJsonAsync("/api/v1/roles",
            new { name = "X", permissions = new[] { new { module = "gl", action = "fly" } } }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, badAction.StatusCode);

        await _admin.PostOkAsync("/api/v1/roles", new { name = "出納", permissions = Array.Empty<object>() });
        var duplicate = await _admin.PostAsJsonAsync("/api/v1/roles", new { name = "出納", permissions = Array.Empty<object>() }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        var builtinName = await _admin.PostAsJsonAsync("/api/v1/roles", new { name = "會計人員", permissions = Array.Empty<object>() }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, builtinName.StatusCode);
    }

    [Fact]
    public async Task Builtin_roles_are_read_only_and_versions_are_checked()
    {
        using var builtin = Put($"/api/v1/roles/{BuiltInRoles.AccountantId}/permissions", new { permissions = Array.Empty<object>() }, 1);
        var response = await _admin.SendAsync(builtin);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("BUILTIN_ROLE_READONLY", await CodeOf(response));

        var role = await _admin.PostOkAsync("/api/v1/roles", new { name = "出納", permissions = Array.Empty<object>() });
        using var stale = Put($"/api/v1/roles/{role.GetProperty("id").GetGuid()}/permissions", new { permissions = Array.Empty<object>() }, 7);
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.SendAsync(stale)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await _admin.PutAsJsonAsync(
            $"/api/v1/roles/{role.GetProperty("id").GetGuid()}/permissions", new { permissions = Array.Empty<object>() }, ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.SendAsync(
            Put($"/api/v1/roles/{Guid.NewGuid()}/permissions", new { permissions = Array.Empty<object>() }, 1))).StatusCode);
    }

    // ---------- password reset and unlock ----------

    [Fact]
    public async Task Admin_can_reset_a_forgotten_password()
    {
        var (amyId, amy) = await SignedInUserAsync("amy", BuiltInRoles.AccountantId);

        var weak = await _admin.PostAsJsonAsync($"/api/v1/users/{amyId}/reset-password", new { temporaryPassword = "amy" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        var reset = await _admin.PostAsJsonAsync($"/api/v1/users/{amyId}/reset-password", new { temporaryPassword = "reset-pass-9" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await amy.GetAsync("/api/v1/companies")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login",
            new { username = "amy", password = "final-pass-1" }, ApiFactory.Json)).StatusCode);
        var signedIn = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username = "amy", password = "reset-pass-9" });
        Assert.True(signedIn.GetProperty("mustChangePassword").GetBoolean());

        Assert.Equal(HttpStatusCode.NotFound, (await _admin.PostAsJsonAsync($"/api/v1/users/{Guid.NewGuid()}/reset-password",
            new { temporaryPassword = "reset-pass-9" }, ApiFactory.Json)).StatusCode);
    }

    [Fact]
    public async Task Admin_can_unlock_before_fifteen_minutes()
    {
        var (amyId, _) = await SignedInUserAsync("amy", BuiltInRoles.AccountantId);
        for (var i = 0; i < 5; i++)
            await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { username = "amy", password = "wrong-pass" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Locked, (await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login",
            new { username = "amy", password = "final-pass-1" }, ApiFactory.Json)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _admin.PostAsync($"/api/v1/users/{amyId}/unlock", null)).StatusCode);

        await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username = "amy", password = "final-pass-1" });
    }

    // ---------- the last administrator cannot be removed ----------

    private async Task<JsonElement> AdminUserAsync() =>
        (await (await _admin.GetAsync("/api/v1/users")).ReadJsonAsync()).EnumerateArray()
            .Single(u => u.GetProperty("username").GetString() == ApiFactory.AdminUsername);

    [Fact]
    public async Task Last_administrator_cannot_be_disabled_or_demoted()
    {
        var admin = await AdminUserAsync();
        var adminId = admin.GetProperty("id").GetGuid();

        using var disable = Put($"/api/v1/users/{adminId}", new { displayName = "管理員", status = "disabled" }, admin.GetProperty("version").GetInt32());
        var disabled = await _admin.SendAsync(disable);
        Assert.Equal(HttpStatusCode.Conflict, disabled.StatusCode);
        Assert.Equal("LAST_ADMINISTRATOR", await CodeOf(disabled));

        using var demote = Put($"/api/v1/users/{adminId}/companies/{_factory.CompanyId}", new { roleId = BuiltInRoles.AccountantId }, 1);
        var demoted = await _admin.SendAsync(demote);
        Assert.Equal(HttpStatusCode.Conflict, demoted.StatusCode);
        Assert.Equal("LAST_ADMINISTRATOR", await CodeOf(demoted));

        // With a second administrator the change is allowed.
        await SignedInUserAsync("deputy", BuiltInRoles.AdministratorId);
        using var demoteAgain = Put($"/api/v1/users/{adminId}/companies/{_factory.CompanyId}", new { roleId = BuiltInRoles.AccountantId }, 1);
        Assert.Equal(HttpStatusCode.OK, (await _admin.SendAsync(demoteAgain)).StatusCode);
    }

    [Fact]
    public async Task Custom_role_edit_cannot_remove_the_last_administrator()
    {
        var role = await _admin.PostOkAsync("/api/v1/roles", new
        {
            name = "總管",
            permissions = Enum.GetValues<PermissionAction>().Select(a => new { module = "system", action = SnakeCase.Of(a) }).ToArray(),
        });
        var roleId = role.GetProperty("id").GetGuid();
        var (bossId, boss) = await SignedInUserAsync("boss", roleId);

        // boss demotes the original admin, leaving boss's custom role as the only administrator.
        var adminId = (await AdminUserAsync()).GetProperty("id").GetGuid();
        using var demote = Put($"/api/v1/users/{adminId}/companies/{_factory.CompanyId}", new { roleId = BuiltInRoles.AccountantId }, 1);
        Assert.Equal(HttpStatusCode.OK, (await boss.SendAsync(demote)).StatusCode);

        using var strip = Put($"/api/v1/roles/{roleId}/permissions", new { permissions = new[] { new { module = "system", action = "view" } } }, 1);
        var response = await boss.SendAsync(strip);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("LAST_ADMINISTRATOR", await CodeOf(response));
        Assert.Equal(HttpStatusCode.OK, (await boss.GetAsync("/api/v1/users")).StatusCode);
    }

    [Fact]
    public async Task Permission_changes_are_audited()
    {
        await _admin.PostOkAsync("/api/v1/roles", new { name = "出納", permissions = new[] { new { module = "cashbook", action = "view" } } });
        var (amyId, _) = await SignedInUserAsync("amy", BuiltInRoles.AccountantId);
        await _admin.PostAsync($"/api/v1/users/{amyId}/unlock", null);
        await _admin.PostAsJsonAsync($"/api/v1/users/{amyId}/reset-password", new { temporaryPassword = "reset-pass-9" }, ApiFactory.Json);

        using var scope = _factory.Services.CreateScope();
        var actions = scope.ServiceProvider.GetRequiredService<LittleLedger.Data.SystemDb.SystemDbContext>()
            .AuditLog.Select(a => a.Action + " " + a.Entity).ToList();
        Assert.Contains("create role", actions);
        Assert.Contains("unlock user", actions);
        Assert.Contains("reset_password user", actions);
    }
}
