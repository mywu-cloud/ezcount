using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleLedger.Core.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class ReceivableTests : IAsyncLifetime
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

    private async Task<int> TrialUsedAsync() =>
        (await (await _admin.GetAsync(C("/trial-status"))).ReadJsonAsync()).GetProperty("used").GetInt32();

    /// <summary>A posted sale on account: 借 應收帳款／貸 銷貨收入, carrying the customer.</summary>
    private async Task<Guid> SaleOnAccountAsync(string amount = "30000.00", string date = "2026-11-05", Guid? customer = null)
    {
        var entry = await _admin.PostOkAsync(C("/journal-entries"), new
        {
            entryDate = date, entryType = "transfer", memo = "11 月貨款",
            lines = new object[]
            {
                new { accountId = _acct["1141"], debit = amount, partnerId = customer ?? _customer },
                new { accountId = _acct["4111"], credit = amount },
            },
        });
        var id = entry.GetProperty("id").GetGuid();
        foreach (var action in new[] { "submit", "approve", "post" })
            (await _admin.PostAsJsonAsync(C($"/journal-entries/{id}/{action}"), new { }, ApiFactory.Json)).EnsureSuccessStatusCode();
        return await OpenLineOfAsync(id);
    }

    private async Task<Guid> OpenLineOfAsync(Guid entryId)
    {
        var open = await (await _admin.GetAsync(C("/receivables"))).ReadJsonAsync();
        return open.EnumerateArray().First(i => i.GetProperty("entryId").GetGuid() == entryId).GetProperty("lineId").GetGuid();
    }

    private object Receipt(Guid line, string amount = "30000.00", string date = "2026-12-05", string method = "bank") => new
    {
        partnerId = _customer, date, paymentMethod = method, note = "匯款",
        allocations = new[] { new { lineId = line, amount } },
    };

    private async Task<JsonElement> ActAsync(Guid id, string action, HttpClient? client = null, object? body = null)
    {
        var r = await (client ?? _admin).PostAsJsonAsync(C($"/receipts/{id}/{action}"), body ?? new { }, ApiFactory.Json);
        Assert.True(r.IsSuccessStatusCode, $"{action} → {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.ReadJsonAsync();
    }

    private async Task<HttpResponseMessage> PutAsync(Guid id, object body, int version, HttpClient? client = null)
    {
        using var put = new HttpRequestMessage(HttpMethod.Put, C($"/receipts/{id}")) { Content = JsonContent.Create(body, options: ApiFactory.Json) };
        put.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await (client ?? _admin).SendAsync(put);
    }

    // ---------- B4 acceptance ----------

    [Fact]
    public async Task Posting_a_receipt_generates_the_entry_and_the_whole_flow_counts_once()
    {
        var line = await SaleOnAccountAsync();
        var before = await TrialUsedAsync();

        var open = await (await _admin.GetAsync(C($"/receivables?partnerId={_customer}"))).ReadJsonAsync();
        Assert.Equal("30000.00", open[0].GetProperty("open").GetString());
        Assert.Equal("2026-12-05", open[0].GetProperty("dueDate").GetString());

        var receipt = await _admin.PostOkAsync(C("/receipts"), Receipt(line));
        var id = receipt.GetProperty("id").GetGuid();
        Assert.Equal("R2026120001", receipt.GetProperty("docNo").GetString());
        Assert.Equal("draft", receipt.GetProperty("status").GetString());
        Assert.Equal("系統管理員", receipt.GetProperty("lock").GetProperty("displayName").GetString());
        Assert.Equal(before + 1, await TrialUsedAsync());

        await ActAsync(id, "submit");
        await ActAsync(id, "approve");
        var posted = await ActAsync(id, "post");
        Assert.Equal("posted", posted.GetProperty("status").GetString());
        Assert.Equal("2026120001", posted.GetProperty("entryNo").GetString());

        var entry = await (await _admin.GetAsync(C($"/journal-entries/{posted.GetProperty("entryId").GetGuid()}"))).ReadJsonAsync();
        Assert.Equal("posted", entry.GetProperty("status").GetString());
        Assert.Equal("receipt", entry.GetProperty("entryType").GetString());
        var lines = entry.GetProperty("lines").EnumerateArray().Select(l =>
            $"{l.GetProperty("accountCode").GetString()} {l.GetProperty("debit").GetString()}/{l.GetProperty("credit").GetString()}").ToList();
        Assert.Equal(2, lines.Count);
        Assert.StartsWith("1113 30000", lines[0]);
        Assert.StartsWith("1141 0", lines[1]);
        Assert.All(entry.GetProperty("lines").EnumerateArray(), l => Assert.Equal(_customer, l.GetProperty("partnerId").GetGuid()));

        // Only the receipt counts; its entry does not.
        Assert.Equal(before + 1, await TrialUsedAsync());
        open = await (await _admin.GetAsync(C($"/receivables?partnerId={_customer}"))).ReadJsonAsync();
        Assert.Empty(open.EnumerateArray());

        // The generated entry cannot be returned to draft in 傳票.
        var back = await _admin.PostAsJsonAsync(C($"/journal-entries/{posted.GetProperty("entryId").GetGuid()}/return"), new { }, ApiFactory.Json);
        Assert.Equal("ENTRY_FROM_DOCUMENT", await CodeOf(back));

        // Voiding reopens the receivable and keeps the slot used.
        var voided = await ActAsync(id, "void", body: new { reason = "客戶退票" });
        Assert.Equal("void", voided.GetProperty("status").GetString());
        entry = await (await _admin.GetAsync(C($"/journal-entries/{posted.GetProperty("entryId").GetGuid()}"))).ReadJsonAsync();
        Assert.Equal("void", entry.GetProperty("status").GetString());
        open = await (await _admin.GetAsync(C($"/receivables?partnerId={_customer}"))).ReadJsonAsync();
        Assert.Equal("30000.00", open[0].GetProperty("open").GetString());
        Assert.Equal(before + 1, await TrialUsedAsync());
    }

    [Fact]
    public async Task Allocations_cannot_exceed_what_is_still_open()
    {
        var line = await SaleOnAccountAsync();
        var first = await _admin.PostOkAsync(C("/receipts"), Receipt(line, amount: "20000.00"));
        Assert.Equal("20000.00", first.GetProperty("total").GetString());
        var forEditor = await (await _admin.GetAsync(C($"/receivables?partnerId={_customer}&exceptReceipt={first.GetProperty("id").GetGuid()}"))).ReadJsonAsync();
        Assert.Equal("30000.00", forEditor[0].GetProperty("open").GetString());

        // The draft already holds 20,000; only 10,000 is left for another receipt.
        var tooMuch = await _admin.PostAsJsonAsync(C("/receipts"), Receipt(line, amount: "10000.01"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMuch.StatusCode);
        Assert.Equal("INVALID_RECEIPT", await CodeOf(tooMuch));
        await _admin.PostOkAsync(C("/receipts"), Receipt(line, amount: "10000.00"));

        var early = await _admin.PostAsJsonAsync(C("/receipts"), Receipt(await SaleOnAccountAsync(date: "2026-12-05"), date: "2026-12-04"), ApiFactory.Json);
        Assert.Equal("INVALID_RECEIPT", await CodeOf(early));

        var card = await _admin.PostAsJsonAsync(C("/receipts"), Receipt(line, method: "credit_card"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, card.StatusCode);

        var vendor = (await _admin.PostOkAsync(C("/partners"), new { kind = "vendor", name = "原料行" })).GetProperty("id").GetGuid();
        var wrong = await _admin.PostAsJsonAsync(C("/receipts"), new
        {
            partnerId = vendor, date = "2026-12-05", paymentMethod = "cash",
            allocations = new[] { new { lineId = line, amount = "1.00" } },
        }, ApiFactory.Json);
        Assert.Equal("INVALID_PARTNER", await CodeOf(wrong));
    }

    [Fact]
    public async Task Drafts_are_edited_under_a_lock()
    {
        var line = await SaleOnAccountAsync();
        var receipt = await _admin.PostOkAsync(C("/receipts"), Receipt(line, amount: "1000.00"));
        var id = receipt.GetProperty("id").GetGuid();
        var sales = await UserAsync("sales1", BuiltInRoles.SalesId);

        // The creator holds the lock; another user is told who is editing.
        var taken = await sales.PostAsJsonAsync(C($"/receipts/{id}/lock"), new { }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        var problem = await taken.ReadJsonAsync();
        Assert.Equal("DOCUMENT_LOCKED", problem.GetProperty("code").GetString());
        Assert.Contains("正在編輯這張收款單", problem.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await PutAsync(id, Receipt(line, amount: "2000.00"), 1, sales)).StatusCode);

        // The creator saves (renews the lock), then releases it.
        var saved = await PutAsync(id, Receipt(line, amount: "2000.00"), 1);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("2000.00", (await saved.ReadJsonAsync()).GetProperty("total").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync(C($"/receipts/{id}/lock"))).StatusCode);

        // Without the lock nobody can save.
        var noLock = await PutAsync(id, Receipt(line, amount: "3000.00"), 2);
        Assert.Equal("LOCK_REQUIRED", await CodeOf(noLock));

        // Now the other user can take it; after 15 idle minutes it is free again.
        var mine = await (await sales.PostAsJsonAsync(C($"/receipts/{id}/lock"), new { }, ApiFactory.Json)).ReadJsonAsync();
        Assert.Equal("測試 sales1", mine.GetProperty("displayName").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.PostAsJsonAsync(C($"/receipts/{id}/lock"), new { }, ApiFactory.Json)).StatusCode);
        _factory.Clock.Advance(TimeSpan.FromMinutes(16));
        var login = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username = ApiFactory.AdminUsername, password = ApiFactory.AdminPassword });
        _admin = _factory.CreateClient(login.GetProperty("accessToken").GetString()!);
        Assert.Equal(HttpStatusCode.OK, (await _admin.PostAsJsonAsync(C($"/receipts/{id}/lock"), new { }, ApiFactory.Json)).StatusCode);

        // Deleting a draft releases its trial slot.
        var used = await TrialUsedAsync();
        using var delete = new HttpRequestMessage(HttpMethod.Delete, C($"/receipts/{id}"));
        delete.Headers.TryAddWithoutValidation("If-Match", "\"2\"");
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.SendAsync(delete)).StatusCode);
        Assert.Equal(used - 1, await TrialUsedAsync());
    }

    [Fact]
    public async Task Separation_of_duties_applies_to_receipts()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
            (await db.Companies.FirstAsync(c => c.Id == Cid)).EnforceSeparationOfDuties = true;
            await db.SaveChangesAsync();
        }
        var line = await SaleOnAccountAsyncWithChiefAsync();
        var id = (await _admin.PostOkAsync(C("/receipts"), Receipt(line))).GetProperty("id").GetGuid();
        await ActAsync(id, "submit");
        var self = await _admin.PostAsJsonAsync(C($"/receipts/{id}/approve"), new { }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        var chief = await UserAsync("chief1", BuiltInRoles.ChiefAccountantId);
        await ActAsync(id, "approve", chief);
        var notApproved = await ActAsync(id, "post", chief);
        Assert.Equal("posted", notApproved.GetProperty("status").GetString());
    }

    /// <summary>With separation of duties on, the sale needs a second person to approve it.</summary>
    private async Task<Guid> SaleOnAccountAsyncWithChiefAsync()
    {
        var entry = await _admin.PostOkAsync(C("/journal-entries"), new
        {
            entryDate = "2026-11-05", entryType = "transfer",
            lines = new object[]
            {
                new { accountId = _acct["1141"], debit = "30000.00", partnerId = _customer },
                new { accountId = _acct["4111"], credit = "30000.00" },
            },
        });
        var id = entry.GetProperty("id").GetGuid();
        var chief = await UserAsync("chief0", BuiltInRoles.ChiefAccountantId);
        (await _admin.PostAsJsonAsync(C($"/journal-entries/{id}/submit"), new { }, ApiFactory.Json)).EnsureSuccessStatusCode();
        (await chief.PostAsJsonAsync(C($"/journal-entries/{id}/approve"), new { }, ApiFactory.Json)).EnsureSuccessStatusCode();
        (await chief.PostAsJsonAsync(C($"/journal-entries/{id}/post"), new { }, ApiFactory.Json)).EnsureSuccessStatusCode();
        return await OpenLineOfAsync(id);
    }

    [Fact]
    public async Task Aging_buckets_by_days_past_the_terms()
    {
        await SaleOnAccountAsync("1000.00", "2026-12-01");   // due 12/31: current
        await SaleOnAccountAsync("2000.00", "2026-10-20");   // due 11/19: 16 days
        await SaleOnAccountAsync("3000.00", "2026-08-01");   // due 8/31: 96 days
        var other = (await _admin.PostOkAsync(C("/partners"), new { kind = "both", name = "小李", paymentTermsDays = 0 })).GetProperty("id").GetGuid();
        var line = await SaleOnAccountAsync("500.00", "2026-09-20", other); // 76 days
        await ActAsync((await _admin.PostOkAsync(C("/receipts"), new
        {
            partnerId = other, date = "2026-12-05", paymentMethod = "cash", allocations = new[] { new { lineId = line, amount = "200.00" } },
        })).GetProperty("id").GetGuid(), "submit");

        var aging = await (await _admin.GetAsync(C("/receivables/aging?asOf=2026-12-05"))).ReadJsonAsync();
        var rows = aging.GetProperty("rows");
        Assert.Equal("大成商行", rows[0].GetProperty("partnerName").GetString());
        Assert.Equal(("1000.00", "2000.00", "3000.00", "6000.00"),
            (rows[0].GetProperty("current").GetString(), rows[0].GetProperty("days1To30").GetString(),
             rows[0].GetProperty("over90").GetString(), rows[0].GetProperty("total").GetString()));
        // The receipt is not posted yet, so the aging still shows the full 500.
        Assert.Equal("500.00", rows[1].GetProperty("days61To90").GetString());
        Assert.Equal("6500.00", aging.GetProperty("totals").GetProperty("total").GetString());
    }

    [Fact]
    public async Task Partners_are_validated_and_journal_lines_need_a_real_partner()
    {
        var dup = await _admin.PostAsJsonAsync(C("/partners"), new { kind = "customer", name = "另一家", taxId = "04595257" }, ApiFactory.Json);
        Assert.Equal("PARTNER_DUPLICATE", await CodeOf(dup));
        var badTax = await _admin.PostAsJsonAsync(C("/partners"), new { kind = "customer", name = "X", taxId = "0459525" }, ApiFactory.Json);
        var p = await badTax.ReadJsonAsync();
        Assert.Equal("統一編號應為 8 碼數字，目前只有 7 碼", p.GetProperty("errors").GetProperty("taxId")[0].GetString());

        var list = await (await _admin.GetAsync(C("/partners?kind=customer"))).ReadJsonAsync();
        Assert.Single(list.EnumerateArray());

        var bad = await _admin.PostAsJsonAsync(C("/journal-entries"), new
        {
            entryDate = "2026-12-05", entryType = "transfer",
            lines = new object[]
            {
                new { accountId = _acct["1141"], debit = "1.00", partnerId = Guid.NewGuid() },
                new { accountId = _acct["4111"], credit = "1.00" },
            },
        }, ApiFactory.Json);
        Assert.Equal("INVALID_PARTNER", await CodeOf(bad));

        // Editing needs If-Match; deactivating keeps the record.
        var got = list[0];
        using var put = new HttpRequestMessage(HttpMethod.Put, C($"/partners/{got.GetProperty("id").GetGuid()}"))
        {
            Content = JsonContent.Create(new { kind = "customer", name = "大成商行", taxId = "04595257", isActive = false }, options: ApiFactory.Json),
        };
        put.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        Assert.Equal(HttpStatusCode.OK, (await _admin.SendAsync(put)).StatusCode);
        Assert.Empty((await (await _admin.GetAsync(C("/partners"))).ReadJsonAsync()).EnumerateArray());
        Assert.Single((await (await _admin.GetAsync(C("/partners?includeInactive=true"))).ReadJsonAsync()).EnumerateArray());
    }

    private async Task<HttpClient> UserAsync(string username, Guid role)
    {
        var id = (await _admin.PostOkAsync("/api/v1/users", TestData.User(username, "temp-pass-1"))).GetProperty("id").GetGuid();
        var assign = await _admin.PutAsJsonAsync($"/api/v1/users/{id}/companies/{Cid}", new { roleId = role }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
        var first = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username, password = "temp-pass-1" });
        var client = _factory.CreateClient(first.GetProperty("accessToken").GetString()!);
        await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }, ApiFactory.Json);
        return client;
    }
}
