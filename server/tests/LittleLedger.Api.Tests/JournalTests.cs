using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Security;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class JournalTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;
    private Dictionary<string, Guid> _acct = null!;
    private Guid Cid => _factory.CompanyId;

    public async Task InitializeAsync()
    {
        _admin = await _factory.CreateAdminClientAsync();
        await _admin.PostOkAsync(C("/accounts/import-template"), new { template = "company" });
        var accounts = await (await _admin.GetAsync(C("/accounts?includeInactive=true"))).ReadJsonAsync();
        _acct = accounts.EnumerateArray().ToDictionary(a => a.GetProperty("code").GetString()!, a => a.GetProperty("id").GetGuid());
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private string C(string suffix) => $"/api/v1/companies/{Cid}{suffix}";

    private object Entry(decimal debit = 1000m, decimal credit = 1000m, string date = "2026-12-05", string type = "payment",
        string debitCode = "6252", string creditCode = "1111", Guid? dept = null) => new
    {
        entryDate = date,
        entryType = type,
        memo = "12 月房租",
        lines = new object[]
        {
            new { accountId = _acct[debitCode], debit = debit.ToString(System.Globalization.CultureInfo.InvariantCulture), memo = "房租", deptId = dept },
            new { accountId = _acct[creditCode], credit = credit.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        },
    };

    private async Task<JsonElement> CreateAsync(HttpClient? client = null, object? body = null) =>
        await (client ?? _admin).PostOkAsync(C("/journal-entries"), body ?? Entry());

    private async Task<HttpResponseMessage> ActAsync(Guid id, string action, HttpClient? client = null, object? body = null) =>
        await (client ?? _admin).PostAsJsonAsync(C($"/journal-entries/{id}/{action}"), body ?? new { }, ApiFactory.Json);

    private async Task<JsonElement> ActOkAsync(Guid id, string action, HttpClient? client = null, object? body = null)
    {
        var r = await ActAsync(id, action, client, body);
        Assert.True(r.IsSuccessStatusCode, $"{action} → {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.ReadJsonAsync();
    }

    private async Task TurnOffSeparationOfDutiesAsync()
    {
        var company = await (await _admin.GetAsync($"/api/v1/companies/{Cid}")).ReadJsonAsync();
        using var put = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/companies/{Cid}")
        {
            Content = JsonContent.Create(new
            {
                name = "小帳房測試有限公司", shortName = "小帳房", taxId = "22099131", orgType = "company", vatType = "general_401",
                fiscalStartMonth = 1, startPeriod = "2026-01", enforceSeparationOfDuties = false,
            }, options: ApiFactory.Json),
        };
        put.Headers.TryAddWithoutValidation("If-Match", company.GetProperty("version").GetInt32().ToString());
        var r = await _admin.SendAsync(put);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.False((await r.ReadJsonAsync()).GetProperty("enforceSeparationOfDuties").GetBoolean());
    }

    /// <summary>Signs in a new user with a role in the company (and optional approval limit / department scope).</summary>
    private async Task<HttpClient> UserAsync(string username, Guid role, string? approveLimit = null, Guid[]? deptScope = null)
    {
        var id = (await _admin.PostOkAsync("/api/v1/users", TestData.User(username, "temp-pass-1"))).GetProperty("id").GetGuid();
        var assign = await _admin.PutAsJsonAsync($"/api/v1/users/{id}/companies/{Cid}", new { roleId = role, approveLimit, deptScope }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
        var first = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username, password = "temp-pass-1" });
        var client = _factory.CreateClient(first.GetProperty("accessToken").GetString()!);
        await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }, ApiFactory.Json);
        return client;
    }

    private static async Task<string?> CodeOf(HttpResponseMessage r) => (await r.ReadJsonAsync()).GetProperty("code").GetString();

    private async Task<Guid> PostedAsync(object? body = null)
    {
        var id = (await CreateAsync(body: body)).GetProperty("id").GetGuid();
        await ActOkAsync(id, "submit");
        await ActOkAsync(id, "approve");
        await ActOkAsync(id, "post");
        return id;
    }

    // ---------- B1 acceptance: unbalanced → 422 UNBALANCED_ENTRY ----------

    [Fact]
    public async Task Unbalanced_entry_can_be_drafted_but_not_submitted()
    {
        var draft = await CreateAsync(body: Entry(debit: 1000m, credit: 900m));
        Assert.Equal("draft", draft.GetProperty("status").GetString());
        Assert.False(draft.GetProperty("isBalanced").GetBoolean());
        Assert.Equal("1000.00", draft.GetProperty("totalDebit").GetString());

        var submit = await ActAsync(draft.GetProperty("id").GetGuid(), "submit");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, submit.StatusCode);
        var problem = await submit.ReadJsonAsync();
        Assert.Equal("UNBALANCED_ENTRY", problem.GetProperty("code").GetString());
        Assert.Contains("相差 NT$ 100", problem.GetProperty("detail").GetString());
    }

    // ---------- the workflow ----------

    [Fact]
    public async Task Draft_submit_approve_post_assigns_continuous_numbers()
    {
        await TurnOffSeparationOfDutiesAsync();
        var created = await CreateAsync();
        Assert.Equal("draft", created.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("entryNo").ValueKind);
        Assert.True(created.GetProperty("countsTowardTrial").GetBoolean());
        var lines = created.GetProperty("lines");
        Assert.Equal("6252", lines[0].GetProperty("accountCode").GetString());
        Assert.Equal("租金支出", lines[0].GetProperty("accountName").GetString());
        var id = created.GetProperty("id").GetGuid();

        Assert.Equal("pending", (await ActOkAsync(id, "submit")).GetProperty("status").GetString());
        var approved = await ActOkAsync(id, "approve");
        Assert.Equal("pending", approved.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, approved.GetProperty("approvedBy").ValueKind);
        var posted = await ActOkAsync(id, "post");
        Assert.Equal("posted", posted.GetProperty("status").GetString());
        Assert.Equal("2026120001", posted.GetProperty("entryNo").GetString());

        Assert.Equal("2026120002", (await (await _admin.GetAsync(C($"/journal-entries/{await PostedAsync()}"))).ReadJsonAsync()).GetProperty("entryNo").GetString());
        var november = await PostedAsync(Entry(date: "2026-11-30"));
        Assert.Equal("2026110001", (await (await _admin.GetAsync(C($"/journal-entries/{november}"))).ReadJsonAsync()).GetProperty("entryNo").GetString());
    }

    [Fact]
    public async Task Concurrent_posts_get_unique_continuous_numbers()
    {
        await TurnOffSeparationOfDutiesAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            var id = (await CreateAsync()).GetProperty("id").GetGuid();
            await ActOkAsync(id, "submit");
            await ActOkAsync(id, "approve");
            ids.Add(id);
        }
        var token = _admin.DefaultRequestHeaders.Authorization!.Parameter!;
        var results = await Task.WhenAll(ids.Select(id => _factory.CreateClient(token)
            .PostAsJsonAsync(C($"/journal-entries/{id}/post"), new { }, ApiFactory.Json)));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var numbers = new List<string>();
        foreach (var r in results) numbers.Add((await r.ReadJsonAsync()).GetProperty("entryNo").GetString()!);
        Assert.Equal(Enumerable.Range(1, 6).Select(n => $"202612{n:0000}"), numbers.Order());
    }

    [Fact]
    public async Task Posting_requires_approval_and_approval_respects_separation_of_duties()
    {
        var id = (await CreateAsync()).GetProperty("id").GetGuid();
        await ActOkAsync(id, "submit");

        var post = await ActAsync(id, "post");
        Assert.Equal(HttpStatusCode.Conflict, post.StatusCode);
        Assert.Equal("ENTRY_NOT_APPROVED", await CodeOf(post));

        // Separation of duties is on by default: the creator cannot approve.
        var self = await ActAsync(id, "approve");
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        Assert.Contains("職能分離", (await self.ReadJsonAsync()).GetProperty("detail").GetString());

        var chief = await UserAsync("chief", BuiltInRoles.ChiefAccountantId);
        await ActOkAsync(id, "approve", chief);
        Assert.Equal("ENTRY_ALREADY_APPROVED", await CodeOf(await ActAsync(id, "approve", chief)));
        Assert.Equal("posted", (await ActOkAsync(id, "post", chief)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Approval_limit_is_enforced()
    {
        var chief = await UserAsync("chief", BuiltInRoles.ChiefAccountantId, approveLimit: "5000.00");
        var small = (await CreateAsync(body: Entry(5000m, 5000m))).GetProperty("id").GetGuid();
        var big = (await CreateAsync(body: Entry(5000.01m, 5000.01m))).GetProperty("id").GetGuid();
        await ActOkAsync(small, "submit");
        await ActOkAsync(big, "submit");

        await ActOkAsync(small, "approve", chief);
        var refused = await ActAsync(big, "approve", chief);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("審核上限", (await refused.ReadJsonAsync()).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Pending_entry_can_be_returned_to_draft_and_edited()
    {
        var chief = await UserAsync("chief", BuiltInRoles.ChiefAccountantId);
        var id = (await CreateAsync()).GetProperty("id").GetGuid();
        await ActOkAsync(id, "submit");
        await ActOkAsync(id, "approve", chief);

        var edit = await _admin.PutAsJsonAsync(C($"/journal-entries/{id}"), Entry(2000m, 2000m), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.PreconditionRequired, edit.StatusCode);

        var returned = await ActOkAsync(id, "return", chief);
        Assert.Equal("draft", returned.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, returned.GetProperty("approvedBy").ValueKind);

        using var put = new HttpRequestMessage(HttpMethod.Put, C($"/journal-entries/{id}")) { Content = JsonContent.Create(Entry(2000m, 2000m), options: ApiFactory.Json) };
        put.Headers.TryAddWithoutValidation("If-Match", returned.GetProperty("version").GetInt32().ToString());
        var updated = await _admin.SendAsync(put);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("2000.00", (await updated.ReadJsonAsync()).GetProperty("totalDebit").GetString());
    }

    // ---------- posted entries are never deleted ----------

    [Fact]
    public async Task Only_drafts_can_be_edited_or_deleted()
    {
        await TurnOffSeparationOfDutiesAsync();
        var draft = await CreateAsync();
        using var del = new HttpRequestMessage(HttpMethod.Delete, C($"/journal-entries/{draft.GetProperty("id").GetGuid()}"));
        del.Headers.TryAddWithoutValidation("If-Match", "1");
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.SendAsync(del)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync(C($"/journal-entries/{draft.GetProperty("id").GetGuid()}"))).StatusCode);

        var posted = await PostedAsync();
        var version = (await (await _admin.GetAsync(C($"/journal-entries/{posted}"))).ReadJsonAsync()).GetProperty("version").GetInt32();
        using var put = new HttpRequestMessage(HttpMethod.Put, C($"/journal-entries/{posted}")) { Content = JsonContent.Create(Entry(), options: ApiFactory.Json) };
        put.Headers.TryAddWithoutValidation("If-Match", version.ToString());
        var edit = await _admin.SendAsync(put);
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        Assert.Contains("作廢", (await edit.ReadJsonAsync()).GetProperty("detail").GetString());

        using var delPosted = new HttpRequestMessage(HttpMethod.Delete, C($"/journal-entries/{posted}"));
        delPosted.Headers.TryAddWithoutValidation("If-Match", version.ToString());
        Assert.Equal("ENTRY_STATUS_INVALID", await CodeOf(await _admin.SendAsync(delPosted)));
    }

    [Fact]
    public async Task Voiding_keeps_the_entry_and_its_number()
    {
        await TurnOffSeparationOfDutiesAsync();
        var id = await PostedAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await ActAsync(id, "void", body: new { reason = "" })).StatusCode);
        var voided = await ActOkAsync(id, "void", body: new { reason = "金額打錯，重開一張" });
        Assert.Equal("void", voided.GetProperty("status").GetString());
        Assert.Equal("2026120001", voided.GetProperty("entryNo").GetString());
        Assert.Equal("金額打錯，重開一張", voided.GetProperty("voidReason").GetString());

        Assert.Equal("ENTRY_STATUS_INVALID", await CodeOf(await ActAsync(id, "void", body: new { reason = "再一次" })));
        Assert.Equal("2026120002", (await (await _admin.GetAsync(C($"/journal-entries/{await PostedAsync()}"))).ReadJsonAsync()).GetProperty("entryNo").GetString());

        var draft = (await CreateAsync()).GetProperty("id").GetGuid();
        Assert.Contains("直接刪除", (await (await ActAsync(draft, "void", body: new { reason = "x" })).ReadJsonAsync()).GetProperty("detail").GetString());
    }

    // ---------- line and account rules ----------

    [Fact]
    public async Task Header_or_inactive_accounts_are_refused_with_422()
    {
        // A8 follow-up: a non-detail account cannot be used in a journal line.
        var header = await _admin.PostAsJsonAsync(C("/journal-entries"), Entry(creditCode: "111"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, header.StatusCode);
        var problem = await header.ReadJsonAsync();
        Assert.Equal("ACCOUNT_NOT_POSTABLE", problem.GetProperty("code").GetString());
        Assert.Contains("第 2 列", problem.GetProperty("detail").GetString());

        using var off = new HttpRequestMessage(HttpMethod.Put, C($"/accounts/{_acct["1112"]}"))
        {
            Content = JsonContent.Create(new { code = "1112", name = "零用金", isActive = false }, options: ApiFactory.Json),
        };
        off.Headers.TryAddWithoutValidation("If-Match", "1");
        await _admin.SendAsync(off);
        Assert.Equal("ACCOUNT_INACTIVE", await CodeOf(await _admin.PostAsJsonAsync(C("/journal-entries"), Entry(creditCode: "1112"), ApiFactory.Json)));
    }

    [Fact]
    public async Task Account_deactivated_after_drafting_blocks_posting()
    {
        await TurnOffSeparationOfDutiesAsync();
        var id = (await CreateAsync(body: Entry(creditCode: "1112"))).GetProperty("id").GetGuid();
        await ActOkAsync(id, "submit");
        await ActOkAsync(id, "approve");
        using var off = new HttpRequestMessage(HttpMethod.Put, C($"/accounts/{_acct["1112"]}"))
        {
            Content = JsonContent.Create(new { code = "1112", name = "零用金", isActive = false }, options: ApiFactory.Json),
        };
        off.Headers.TryAddWithoutValidation("If-Match", "1");
        await _admin.SendAsync(off);

        Assert.Equal("ACCOUNT_INACTIVE", await CodeOf(await ActAsync(id, "post")));
    }

    [Fact]
    public async Task Line_format_errors()
    {
        var bothSides = await _admin.PostAsJsonAsync(C("/journal-entries"), new
        {
            entryDate = "2026-12-05", entryType = "transfer",
            lines = new object[] { new { accountId = _acct["6252"], debit = "10", credit = "10" }, new { accountId = _acct["1111"], credit = "10" } },
        }, ApiFactory.Json);
        Assert.Equal("INVALID_LINE", await CodeOf(bothSides));

        var number = await _admin.PostAsJsonAsync(C("/journal-entries"), new
        {
            entryDate = "2026-12-05", entryType = "transfer",
            lines = new object[] { new { accountId = _acct["6252"], debit = 10 }, new { accountId = _acct["1111"], credit = "10" } },
        }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, number.StatusCode);

        var missing = await _admin.PostAsJsonAsync(C("/journal-entries"), new { lines = new object[] { new { debit = "1" } } }, ApiFactory.Json);
        var errors = (await missing.ReadJsonAsync()).GetProperty("errors");
        Assert.True(errors.TryGetProperty("entryDate", out _));
        Assert.True(errors.TryGetProperty("entryType", out _));
        Assert.True(errors.TryGetProperty("lines[0].accountId", out _));

        Assert.Equal("ENTRY_TYPE_SYSTEM_ONLY", await CodeOf(await _admin.PostAsJsonAsync(C("/journal-entries"), Entry(type: "closing"), ApiFactory.Json)));
    }

    [Fact]
    public async Task Opening_entries_do_not_count_toward_the_trial()
    {
        var opening = await CreateAsync(body: Entry(type: "opening", debitCode: "1113", creditCode: "3111"));
        Assert.False(opening.GetProperty("countsTowardTrial").GetBoolean());
    }

    // ---------- periods ----------

    [Fact]
    public async Task Dates_before_the_start_month_are_refused()
    {
        var r = await _admin.PostAsJsonAsync(C("/journal-entries"), Entry(date: "2025-12-31"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        Assert.Equal("BEFORE_START_PERIOD", await CodeOf(r));
    }

    [Fact]
    public async Task Closed_period_refuses_every_write_with_409()
    {
        await TurnOffSeparationOfDutiesAsync();
        var posted = await PostedAsync(Entry(date: "2026-11-15"));
        var draft = (await CreateAsync(body: Entry(date: "2026-11-20"))).GetProperty("id").GetGuid();

        // Close 2026-11 directly in the book (closing itself is B7).
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
            var location = await db.Companies.Where(c => c.Id == Cid).Select(c => c.DbLocation).SingleAsync();
            await using var book = await _factory.Services.GetRequiredService<CompanyBooks>().OpenAsync(Cid, location);
            book.Periods.Add(new Period { Id = Guid.NewGuid(), Year = 2026, Month = 11, Status = PeriodStatus.Closed });
            await book.SaveChangesAsync();
        }

        var create = await _admin.PostAsJsonAsync(C("/journal-entries"), Entry(date: "2026-11-30"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Equal("PERIOD_CLOSED", await CodeOf(create));
        Assert.Equal("PERIOD_CLOSED", await CodeOf(await ActAsync(posted, "void", body: new { reason = "x" })));
        Assert.Equal("PERIOD_CLOSED", await CodeOf(await ActAsync(draft, "submit")));

        // Moving a December draft into November is refused too.
        var dec = (await CreateAsync()).GetProperty("id").GetGuid();
        using var move = new HttpRequestMessage(HttpMethod.Put, C($"/journal-entries/{dec}")) { Content = JsonContent.Create(Entry(date: "2026-11-30"), options: ApiFactory.Json) };
        move.Headers.TryAddWithoutValidation("If-Match", "1");
        Assert.Equal("PERIOD_CLOSED", await CodeOf(await _admin.SendAsync(move)));
    }

    // ---------- data scope and listing ----------

    [Fact]
    public async Task Department_scope_limits_what_a_user_sees_and_writes()
    {
        var deptA = Guid.NewGuid();
        var deptB = Guid.NewGuid();
        var clerk = await UserAsync("clerk", BuiltInRoles.AccountantId, deptScope: [deptA]);
        var hidden = (await CreateAsync(body: Entry(dept: deptB))).GetProperty("id").GetGuid();
        var visible = (await CreateAsync(body: Entry(dept: deptA))).GetProperty("id").GetGuid();

        var list = (await (await clerk.GetAsync(C("/journal-entries"))).ReadJsonAsync()).EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(visible, list);
        Assert.DoesNotContain(hidden, list);
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.GetAsync(C($"/journal-entries/{hidden}"))).StatusCode);

        var write = await clerk.PostAsJsonAsync(C("/journal-entries"), Entry(dept: deptB), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Contains("部門", (await write.ReadJsonAsync()).GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Created, (await clerk.PostAsJsonAsync(C("/journal-entries"), Entry(dept: deptA), ApiFactory.Json)).StatusCode);
    }

    [Fact]
    public async Task List_filters_by_date_and_status()
    {
        await TurnOffSeparationOfDutiesAsync();
        await PostedAsync(Entry(date: "2026-11-10"));
        await CreateAsync(body: Entry(date: "2026-12-01"));

        var novResponse = await _admin.GetAsync(C("/journal-entries?from=2026-11-01&to=2026-11-30"));
        Assert.True(novResponse.IsSuccessStatusCode, await novResponse.Content.ReadAsStringAsync());
        var nov = (await novResponse.ReadJsonAsync()).EnumerateArray().ToList();
        Assert.Single(nov);
        Assert.Equal(JsonValueKind.Null, nov[0].GetProperty("lines").ValueKind);
        var draftResponse = await _admin.GetAsync(C("/journal-entries?status=draft"));
        Assert.True(draftResponse.IsSuccessStatusCode, await draftResponse.Content.ReadAsStringAsync());
        var drafts = (await draftResponse.ReadJsonAsync()).EnumerateArray().ToList();
        Assert.Equal("2026-12-01", Assert.Single(drafts).GetProperty("entryDate").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.GetAsync(C("/journal-entries?from=2026-12-02&to=2026-12-01"))).StatusCode);
    }

    [Fact]
    public async Task Every_step_is_audited()
    {
        await TurnOffSeparationOfDutiesAsync();
        var id = await PostedAsync();
        await ActOkAsync(id, "void", body: new { reason = "測試作廢" });

        using var scope = _factory.Services.CreateScope();
        var actions = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().AuditLog
            .Where(a => a.Entity == "journal_entry" && a.EntityId == id.ToString()).OrderBy(a => a.Id).Select(a => a.Action).ToListAsync();
        Assert.Equal(["create", "submit", "approve", "post", "void"], actions);
    }

    // ---------- 常用分錄範本 (B2) ----------

    private object Template(string name = "每月房租", string? rent = "25000.00") => new
    {
        name,
        entryType = "payment",
        memo = "房租",
        lines = new object[]
        {
            new { accountId = _acct["6252"], debit = rent, memo = "房租" },
            new { accountId = _acct["1111"] },
        },
    };

    [Fact]
    public async Task Templates_are_saved_listed_and_deleted_without_counting_toward_the_trial()
    {
        var created = await _admin.PostOkAsync(C("/journal-templates"), Template());
        Assert.Equal("每月房租", created.GetProperty("name").GetString());
        var lines = created.GetProperty("lines");
        Assert.Equal("6252", lines[0].GetProperty("accountCode").GetString());
        Assert.Equal("25000.00", lines[0].GetProperty("debit").GetString());
        Assert.Equal("0.00", lines[1].GetProperty("credit").GetString());

        // A template with no amounts at all is fine.
        await _admin.PostOkAsync(C("/journal-templates"), Template("固定科目", rent: null));

        var list = await (await _admin.GetAsync(C("/journal-templates"))).ReadJsonAsync();
        Assert.Equal(["固定科目", "每月房租"], list.EnumerateArray().Select(t => t.GetProperty("name").GetString()));

        var trial = await (await _admin.GetAsync(C("/trial-status"))).ReadJsonAsync();
        Assert.Equal(0, trial.GetProperty("used").GetInt32());

        var dup = await _admin.PostAsJsonAsync(C("/journal-templates"), Template(), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        Assert.Equal("TEMPLATE_NAME_TAKEN", await CodeOf(dup));

        var id = created.GetProperty("id").GetGuid();
        var noIfMatch = await _admin.DeleteAsync(C($"/journal-templates/{id}"));
        Assert.Equal(HttpStatusCode.PreconditionRequired, noIfMatch.StatusCode);
        var delete = new HttpRequestMessage(HttpMethod.Delete, C($"/journal-templates/{id}"));
        delete.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.SendAsync(delete)).StatusCode);
        list = await (await _admin.GetAsync(C("/journal-templates"))).ReadJsonAsync();
        Assert.Single(list.EnumerateArray());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var actions = await db.AuditLog.Where(a => a.Entity == "journal_template").OrderBy(a => a.Id).Select(a => a.Action).ToListAsync();
        Assert.Equal(["create", "create", "delete"], actions);
    }

    [Fact]
    public async Task Template_rules_are_checked_on_the_server()
    {
        var header = await _admin.PostAsJsonAsync(C("/journal-templates"), new
        {
            name = "錯誤", entryType = "transfer",
            lines = new object[] { new { accountId = _acct["6252"], debit = "1.00", credit = "1.00" } },
        }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, header.StatusCode);
        Assert.Equal("INVALID_TEMPLATE", await CodeOf(header));

        var noType = await _admin.PostAsJsonAsync(C("/journal-templates"), new { name = "x", lines = Array.Empty<object>() }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, noType.StatusCode);
    }

    [Fact]
    public async Task Auditors_can_read_templates_but_not_save_them()
    {
        await _admin.PostOkAsync(C("/journal-templates"), Template());
        var auditor = await UserAsync("auditor1", BuiltInRoles.AuditorId);
        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync(C("/journal-templates"))).StatusCode);
        var save = await auditor.PostAsJsonAsync(C("/journal-templates"), Template("查帳者的範本"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Forbidden, save.StatusCode);
    }
}
