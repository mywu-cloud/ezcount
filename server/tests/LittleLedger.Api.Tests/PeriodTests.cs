using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using LittleLedger.Core.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

/// <summary>B7 月結與關帳: after closing, every write dated in the month gets 409 PERIOD_CLOSED.</summary>
public class PeriodTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;
    private Dictionary<string, Guid> _acct = null!;
    private Guid _customer;
    private Guid Cid => _factory.CompanyId;

    public async Task InitializeAsync()
    {
        _admin = await _factory.CreateAdminClientAsync();
        await _admin.PostOkAsync(C("/accounts/import-template"), new { template = "company" });
        var accounts = await (await _admin.GetAsync(C("/accounts?includeInactive=true"))).ReadJsonAsync();
        _acct = accounts.EnumerateArray().ToDictionary(a => a.GetProperty("code").GetString()!, a => a.GetProperty("id").GetGuid());
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
            (await db.Companies.FirstAsync(c => c.Id == Cid)).EnforceSeparationOfDuties = false;
            await db.SaveChangesAsync();
        }
        _customer = (await _admin.PostOkAsync(C("/partners"), new { kind = "customer", name = "大成商行", taxId = "04595257", paymentTermsDays = 30 }))
            .GetProperty("id").GetGuid();
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private string C(string suffix) => $"/api/v1/companies/{Cid}{suffix}";

    private static async Task<string?> CodeOf(HttpResponseMessage r) => (await r.ReadJsonAsync()).GetProperty("code").GetString();

    private Task<HttpResponseMessage> CloseAsync(string ym, HttpClient? client = null) =>
        (client ?? _admin).PostAsJsonAsync(C($"/periods/{ym}/close"), new { }, ApiFactory.Json);

    private Task<HttpResponseMessage> ReopenAsync(string ym, string? reason = "補登漏記的發票", HttpClient? client = null) =>
        (client ?? _admin).PostAsJsonAsync(C($"/periods/{ym}/reopen"), new { reason }, ApiFactory.Json);

    private async Task CloseThroughAsync(string last)
    {
        for (var m = new DateOnly(2026, 1, 1); m.ToString("yyyy-MM") is var ym && string.CompareOrdinal(ym, last) <= 0; m = m.AddMonths(1))
        {
            var r = await CloseAsync(ym);
            Assert.True(r.IsSuccessStatusCode, $"close {ym} → {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        }
    }

    private object Entry(string date, string debitCode = "6252", string creditCode = "1111", string amount = "1000.00", Guid? partner = null) => new
    {
        entryDate = date, entryType = "transfer", memo = "測試",
        lines = new object[]
        {
            new { accountId = _acct[debitCode], debit = amount, partnerId = partner },
            new { accountId = _acct[creditCode], credit = amount },
        },
    };

    private async Task<Guid> PostedEntryAsync(string date, string debitCode = "6252", string creditCode = "1111", string amount = "1000.00", Guid? partner = null)
    {
        var id = (await _admin.PostOkAsync(C("/journal-entries"), Entry(date, debitCode, creditCode, amount, partner))).GetProperty("id").GetGuid();
        foreach (var action in new[] { "submit", "approve", "post" })
            (await _admin.PostAsJsonAsync(C($"/journal-entries/{id}/{action}"), new { }, ApiFactory.Json)).EnsureSuccessStatusCode();
        return id;
    }

    private async Task<JsonElement> PeriodAsync(string ym) =>
        (await (await _admin.GetAsync(C("/periods"))).ReadJsonAsync()).GetProperty("periods").EnumerateArray()
        .First(p => p.GetProperty("period").GetString() == ym);

    private async Task<int> TrialUsedAsync() =>
        (await (await _admin.GetAsync(C("/trial-status"))).ReadJsonAsync()).GetProperty("used").GetInt32();

    private async Task<HttpClient> UserAsync(string username, Guid role)
    {
        var id = (await _admin.PostOkAsync("/api/v1/users", TestData.User(username, "temp-pass-1"))).GetProperty("id").GetGuid();
        (await _admin.PutAsJsonAsync($"/api/v1/users/{id}/companies/{Cid}", new { roleId = role }, ApiFactory.Json)).EnsureSuccessStatusCode();
        var first = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username, password = "temp-pass-1" });
        var client = _factory.CreateClient(first.GetProperty("accessToken").GetString()!);
        await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }, ApiFactory.Json);
        return client;
    }

    // ---------- listing and order ----------

    [Fact]
    public async Task Months_are_listed_from_the_start_month_to_the_last_ended_month()
    {
        var list = await (await _admin.GetAsync(C("/periods"))).ReadJsonAsync();
        Assert.Equal("2026-01", list.GetProperty("startPeriod").GetString());
        var months = list.GetProperty("periods").EnumerateArray().Select(p => p.GetProperty("period").GetString()).ToList();
        Assert.Equal(11, months.Count); // the clock is 2026-12-05: December has not ended
        Assert.Equal("2026-11", months[0]);
        Assert.Equal("2026-01", months[^1]);
        Assert.All(list.GetProperty("periods").EnumerateArray(), p => Assert.Equal("open", p.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task Months_close_in_order_and_only_after_they_end()
    {
        var skip = await CloseAsync("2026-02");
        Assert.Equal(HttpStatusCode.Conflict, skip.StatusCode);
        Assert.Equal("PERIOD_CLOSE_ORDER", await CodeOf(skip));

        var current = await CloseAsync("2026-12");
        Assert.Equal(HttpStatusCode.Conflict, current.StatusCode);
        Assert.Equal("PERIOD_NOT_ENDED", await CodeOf(current));

        var early = await CloseAsync("2025-12");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, early.StatusCode);

        var bad = await CloseAsync("2026-13");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var jan = await CloseAsync("2026-01");
        Assert.Equal(HttpStatusCode.OK, jan.StatusCode);
        var dto = await jan.ReadJsonAsync();
        Assert.Equal("closed", dto.GetProperty("status").GetString());
        Assert.Equal("系統管理員", dto.GetProperty("closedByName").GetString());

        var again = await CloseAsync("2026-01");
        Assert.Equal("PERIOD_ALREADY_CLOSED", await CodeOf(again));
    }

    [Fact]
    public async Task Unposted_work_in_the_month_blocks_closing()
    {
        await CloseThroughAsync("2026-09");
        var draft = (await _admin.PostOkAsync(C("/journal-entries"), Entry("2026-10-15"))).GetProperty("id").GetGuid();
        Assert.Equal(1, (await PeriodAsync("2026-10")).GetProperty("unpostedEntries").GetInt32());

        var blocked = await CloseAsync("2026-10");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var problem = await blocked.ReadJsonAsync();
        Assert.Equal("PERIOD_HAS_UNPOSTED", problem.GetProperty("code").GetString());
        Assert.Contains("1 張未過帳傳票", problem.GetProperty("detail").GetString());

        var entry = await (await _admin.GetAsync(C($"/journal-entries/{draft}"))).ReadJsonAsync();
        using var delete = new HttpRequestMessage(HttpMethod.Delete, C($"/journal-entries/{draft}"));
        delete.Headers.TryAddWithoutValidation("If-Match", entry.GetProperty("version").GetInt32().ToString());
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.SendAsync(delete)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync("2026-10")).StatusCode);
    }

    // ---------- the acceptance criterion ----------

    [Fact]
    public async Task Every_write_into_a_closed_month_is_refused_with_PERIOD_CLOSED()
    {
        var posted = await PostedEntryAsync("2026-11-10");
        var sale = await PostedEntryAsync("2026-11-12", "1141", "4111", "30000.00", _customer);
        var card = await _admin.PostOkAsync(C("/quick-entries"), new
        {
            kind = "expense", date = "2026-11-20", categoryCode = "rent", paymentMethod = "cash", amount = "25000.00", counterpartyName = "房東",
        });
        var draft = await _admin.PostOkAsync(C("/journal-entries"), Entry("2026-12-03"));
        await CloseThroughAsync("2026-11");
        var used = await TrialUsedAsync();

        async Task Refused(HttpResponseMessage r, string what)
        {
            Assert.True(r.StatusCode == HttpStatusCode.Conflict, $"{what} → {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
            Assert.Equal("PERIOD_CLOSED", await CodeOf(r));
        }

        await Refused(await _admin.PostAsJsonAsync(C("/journal-entries"), Entry("2026-11-30"), ApiFactory.Json), "new entry");
        using (var move = new HttpRequestMessage(HttpMethod.Put, C($"/journal-entries/{draft.GetProperty("id").GetGuid()}"))
               { Content = JsonContent.Create(Entry("2026-11-28"), options: ApiFactory.Json) })
        {
            move.Headers.TryAddWithoutValidation("If-Match", draft.GetProperty("version").GetInt32().ToString());
            await Refused(await _admin.SendAsync(move), "move a draft into November");
        }
        await Refused(await _admin.PostAsJsonAsync(C($"/journal-entries/{posted}/void"), new { reason = "打錯" }, ApiFactory.Json), "void");
        await Refused(await _admin.PostAsJsonAsync(C("/quick-entries"), new
        {
            kind = "expense", date = "2026-11-21", categoryCode = "rent", paymentMethod = "cash", amount = "100.00",
        }, ApiFactory.Json), "quick entry");
        await Refused(await _admin.PostAsJsonAsync(C($"/quick-entries/{card.GetProperty("id").GetGuid()}/void"), new { reason = "重複" }, ApiFactory.Json),
            "void a quick entry");
        using (var form = new MultipartFormDataContent())
        {
            var file = new ByteArrayContent("%PDF-1.4\n"u8.ToArray());
            file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            form.Add(file, "file", "receipt.pdf");
            await Refused(await _admin.PostAsync(C($"/quick-entries/{card.GetProperty("id").GetGuid()}/attachments"), form), "attachment");
        }
        var lineId = (await (await _admin.GetAsync(C("/receivables"))).ReadJsonAsync()).EnumerateArray()
            .First(i => i.GetProperty("entryId").GetGuid() == sale).GetProperty("lineId").GetGuid();
        await Refused(await _admin.PostAsJsonAsync(C("/receipts"), new
        {
            partnerId = _customer, date = "2026-11-30", paymentMethod = "cash", allocations = new[] { new { lineId, amount = "30000.00" } },
        }, ApiFactory.Json), "receipt");
        await Refused(await _admin.PostAsJsonAsync(C("/withholdings"), new
        {
            incomeType = "professional", payeeName = "林會計師", payeeId = "A123456789", payeeAddress = "臺北市", payDate = "2026-11-30",
            gross = "30000", paymentMethod = "cash", detailCode = "11",
        }, ApiFactory.Json), "withholding");

        Assert.Equal(used, await TrialUsedAsync());
        // December is still open.
        Assert.Equal(HttpStatusCode.Created, (await _admin.PostAsJsonAsync(C("/journal-entries"), Entry("2026-12-04"), ApiFactory.Json)).StatusCode);
    }

    // ---------- reopen ----------

    [Fact]
    public async Task Only_the_administrator_reopens_and_from_the_last_closed_month_back()
    {
        await CloseThroughAsync("2026-03");
        var chief = await UserAsync("chief", BuiltInRoles.ChiefAccountantId);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync("2026-04", chief)).StatusCode); // gl.post may close
        Assert.Equal(HttpStatusCode.Forbidden, (await ReopenAsync("2026-04", client: chief)).StatusCode);

        var noReason = await ReopenAsync("2026-04", reason: " ");
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        var order = await ReopenAsync("2026-03");
        Assert.Equal("PERIOD_REOPEN_ORDER", await CodeOf(order));

        var reopened = await ReopenAsync("2026-04");
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        var dto = await reopened.ReadJsonAsync();
        Assert.Equal("open", dto.GetProperty("status").GetString());
        Assert.Equal("補登漏記的發票", dto.GetProperty("reopenReason").GetString());
        Assert.Equal("PERIOD_NOT_CLOSED", await CodeOf(await ReopenAsync("2026-04")));

        // Writes work again, and the audit log has both actions.
        await PostedEntryAsync("2026-04-30");
        var log = await (await _admin.GetAsync($"/api/v1/audit-log?companyId={Cid}&entity=period")).ReadJsonAsync();
        var actions = log.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("action").GetString()).ToList();
        Assert.Contains("close", actions);
        Assert.Contains("reopen", actions);
    }

    [Fact]
    public async Task Start_month_and_fiscal_year_are_fixed_once_a_month_is_closed()
    {
        await CloseThroughAsync("2026-01");
        var company = await (await _admin.GetAsync($"/api/v1/companies/{Cid}")).ReadJsonAsync();
        using var put = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/companies/{Cid}")
        {
            Content = JsonContent.Create(new
            {
                name = "小帳房測試有限公司", shortName = "小帳房", taxId = "22099131", orgType = "company", vatType = "general_401",
                fiscalStartMonth = 1, startPeriod = "2025-07",
            }, options: ApiFactory.Json),
        };
        put.Headers.TryAddWithoutValidation("If-Match", company.GetProperty("version").GetInt32().ToString());
        var r = await _admin.SendAsync(put);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("PERIOD_SETTINGS_LOCKED", await CodeOf(r));
    }

    // ---------- year end ----------

    [Fact]
    public async Task Closing_the_fiscal_year_end_books_a_closing_entry_that_does_not_count_and_reopening_voids_it()
    {
        await PostedEntryAsync("2026-03-10", "1111", "4111", "80000.00");   // 銷貨收入 80,000
        await PostedEntryAsync("2026-06-10", "6252", "1111", "30000.00");   // 租金支出 30,000
        await PostedEntryAsync("2026-12-01", "6252", "1111", "5000.00");    // 租金支出 5,000
        _factory.Clock.SetUtcNow(new DateTimeOffset(2027, 1, 2, 1, 0, 0, TimeSpan.Zero));
        var signedIn = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login",
            new { username = ApiFactory.AdminUsername, password = ApiFactory.AdminPassword });
        _admin.DefaultRequestHeaders.Authorization = new("Bearer", signedIn.GetProperty("accessToken").GetString());
        var used = await TrialUsedAsync();

        await CloseThroughAsync("2026-11");
        Assert.True((await PeriodAsync("2026-12")).GetProperty("isFiscalYearEnd").GetBoolean());
        var dec = await (await CloseAsync("2026-12")).ReadJsonAsync();
        var entryId = dec.GetProperty("closingEntryId").GetGuid();
        Assert.Equal("2026120002", dec.GetProperty("closingEntryNo").GetString());

        var entry = await (await _admin.GetAsync(C($"/journal-entries/{entryId}"))).ReadJsonAsync();
        Assert.Equal(("closing", "posted", "2026-12-31"),
            (entry.GetProperty("entryType").GetString(), entry.GetProperty("status").GetString(), entry.GetProperty("entryDate").GetString()));
        var lines = entry.GetProperty("lines").EnumerateArray()
            .Select(l => (l.GetProperty("accountId").GetGuid(), l.GetProperty("debit").GetString(), l.GetProperty("credit").GetString()))
            .ToList();
        Assert.Contains((_acct["4111"], "80000.00", "0.00"), lines);
        Assert.Contains((_acct["6252"], "0.00", "35000.00"), lines);
        Assert.Contains((_acct["3351"], "0.00", "45000.00"), lines);
        Assert.Equal(3, lines.Count);
        Assert.Equal(used, await TrialUsedAsync()); // 結轉傳票不計筆數

        var reopened = await (await ReopenAsync("2026-12")).ReadJsonAsync();
        Assert.Equal(JsonValueKind.Null, reopened.GetProperty("closingEntryId").ValueKind);
        var voided = await (await _admin.GetAsync(C($"/journal-entries/{entryId}"))).ReadJsonAsync();
        Assert.Equal("void", voided.GetProperty("status").GetString());
        Assert.Equal("2026120002", voided.GetProperty("entryNo").GetString());

        // Closing again books a fresh entry from the (unchanged) balances, ignoring the voided one.
        var again = await (await CloseAsync("2026-12")).ReadJsonAsync();
        Assert.NotEqual(entryId, again.GetProperty("closingEntryId").GetGuid());
        Assert.Equal("2026120003", again.GetProperty("closingEntryNo").GetString());
    }
}
