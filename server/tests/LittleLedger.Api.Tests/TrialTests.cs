using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleLedger.Api.Features.Trial;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

/// <summary>01-product-and-trial.md 試用版的驗收條件 1–3 and 5–7 (4 is in QuickEntryTests; 7's print and export use the B8 reports).</summary>
public class TrialTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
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

    private object Entry(string type = "payment") => new
    {
        entryDate = "2026-12-05",
        entryType = type,
        lines = new object[]
        {
            new { accountId = _acct[type == "opening" ? "1113" : "6252"], debit = "100" },
            new { accountId = _acct[type == "opening" ? "3111" : "1111"], credit = "100" },
        },
    };

    private Task<HttpResponseMessage> CreateAsync(HttpClient? client = null, string type = "payment") =>
        (client ?? _admin).PostAsJsonAsync(C("/journal-entries"), Entry(type), ApiFactory.Json);

    private async Task<List<Guid>> CreateManyAsync(int count)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var r = await CreateAsync();
            Assert.True(r.StatusCode == HttpStatusCode.Created, $"entry {i + 1}: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
            ids.Add((await r.ReadJsonAsync()).GetProperty("id").GetGuid());
        }
        return ids;
    }

    private async Task<JsonElement> StatusAsync(HttpClient? client = null) => await ((client ?? _admin).GetAsync(C("/trial-status"))).Result.ReadJsonAsync();

    private async Task AssertRejectedAsync(HttpResponseMessage r)
    {
        Assert.Equal(HttpStatusCode.PaymentRequired, r.StatusCode);
        var p = await r.ReadJsonAsync();
        Assert.Equal("https://littleledger.tw/problems/trial-limit", p.GetProperty("type").GetString());
        Assert.Equal("試用版已達 20 筆上限", p.GetProperty("title").GetString());
        Assert.Equal("TRIAL_LIMIT_REACHED", p.GetProperty("code").GetString());
        Assert.Equal(20, p.GetProperty("used").GetInt32());
        Assert.Equal(20, p.GetProperty("limit").GetInt32());
        Assert.Contains("現有資料會完整保留", p.GetProperty("detail").GetString());
    }

    private async Task<JsonElement> ActAsync(Guid id, string action, object? body = null)
    {
        var r = await _admin.PostAsJsonAsync(C($"/journal-entries/{id}/{action}"), body ?? new { }, ApiFactory.Json);
        Assert.True(r.IsSuccessStatusCode, $"{action}: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        return await r.ReadJsonAsync();
    }

    private async Task PostAsync(Guid id)
    {
        await ActAsync(id, "submit");
        await ActAsync(id, "approve");
        await ActAsync(id, "post");
    }

    private async Task TurnOffSeparationOfDutiesAsync()
    {
        var company = await (await _admin.GetAsync($"/api/v1/companies/{Cid}")).ReadJsonAsync();
        using var put = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/companies/{Cid}")
        {
            Content = JsonContent.Create(new
            {
                name = "小帳房測試有限公司", shortName = "小帳房", taxId = "22099131", orgType = "company", vatType = "general_401",
                startPeriod = "2026-01", enforceSeparationOfDuties = false,
            }, options: ApiFactory.Json),
        };
        put.Headers.TryAddWithoutValidation("If-Match", company.GetProperty("version").GetInt32().ToString());
        Assert.Equal(HttpStatusCode.OK, (await _admin.SendAsync(put)).StatusCode);
    }

    // 1. 建立第 20 筆成功，第 21 筆被 API 拒絕並回 402。
    [Fact]
    public async Task Criterion1_twentieth_succeeds_twenty_first_gets_402()
    {
        await CreateManyAsync(19);
        var s19 = await StatusAsync();
        Assert.Equal((19, 1, true), (s19.GetProperty("used").GetInt32(), s19.GetProperty("remaining").GetInt32(), s19.GetProperty("warning").GetBoolean()));

        Assert.Equal(HttpStatusCode.Created, (await CreateAsync()).StatusCode);
        await AssertRejectedAsync(await CreateAsync());

        var s = await StatusAsync();
        Assert.Equal("trial", s.GetProperty("edition").GetString());
        Assert.Equal((20, 20, 0, true), (s.GetProperty("used").GetInt32(), s.GetProperty("limit").GetInt32(), s.GetProperty("remaining").GetInt32(), s.GetProperty("full").GetBoolean()));
    }

    // 2. 建立 20 筆草稿後刪除 1 筆，可再建立 1 筆。
    [Fact]
    public async Task Criterion2_deleting_a_draft_frees_a_slot()
    {
        var ids = await CreateManyAsync(20);
        using var del = new HttpRequestMessage(HttpMethod.Delete, C($"/journal-entries/{ids[0]}"));
        del.Headers.TryAddWithoutValidation("If-Match", "1");
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.SendAsync(del)).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await CreateAsync()).StatusCode);
        await AssertRejectedAsync(await CreateAsync());
    }

    // 3. 作廢 1 筆已過帳傳票後，仍不能建立第 21 筆。
    [Fact]
    public async Task Criterion3_voiding_does_not_free_a_slot()
    {
        await TurnOffSeparationOfDutiesAsync();
        var ids = await CreateManyAsync(20);
        await PostAsync(ids[0]);
        await ActAsync(ids[0], "void", new { reason = "測試" });

        await AssertRejectedAsync(await CreateAsync());
        Assert.Equal(20, (await StatusAsync()).GetProperty("used").GetInt32());
    }

    // 5. 期初開帳、主檔、月結結轉不計入。
    [Fact]
    public async Task Criterion5_opening_entries_master_data_and_closing_entries_do_not_count()
    {
        await CreateManyAsync(20);

        // 期初開帳
        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(type: "opening")).StatusCode);
        // 主檔：科目、使用者
        var header = (await (await _admin.GetAsync(C("/accounts"))).ReadJsonAsync()).EnumerateArray()
            .Single(a => a.GetProperty("code").GetString() == "111").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await _admin.PostAsJsonAsync(C("/accounts"), new { code = "1114", name = "外幣存款", parentId = header }, ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await _admin.PostAsJsonAsync("/api/v1/users", TestData.User("amy"), ApiFactory.Json)).StatusCode);
        // 月結結轉: system-generated (B7) with counts_toward_trial = false.
        using (var scope = _factory.Services.CreateScope())
        {
            var location = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Companies.Where(c => c.Id == Cid).Select(c => c.DbLocation).SingleAsync();
            await using var book = await _factory.Services.GetRequiredService<CompanyBooks>().OpenAsync(Cid, location);
            book.JournalEntries.Add(new JournalEntry
            {
                Id = Guid.NewGuid(), EntryDate = new DateOnly(2026, 12, 31), EntryType = LittleLedger.Core.Accounting.EntryType.Closing,
                Status = LittleLedger.Core.Accounting.EntryStatus.Posted, CountsTowardTrial = false, Memo = "月結結轉",
            });
            await book.SaveChangesAsync();
        }

        Assert.Equal(20, (await StatusAsync()).GetProperty("used").GetInt32());
    }

    [Fact]
    public async Task Turning_an_opening_draft_into_a_counted_entry_needs_a_free_slot()
    {
        var opening = (await (await CreateAsync(type: "opening")).ReadJsonAsync()).GetProperty("id").GetGuid();
        await CreateManyAsync(20);

        using var put = new HttpRequestMessage(HttpMethod.Put, C($"/journal-entries/{opening}")) { Content = JsonContent.Create(Entry("payment"), options: ApiFactory.Json) };
        put.Headers.TryAddWithoutValidation("If-Match", "1");
        await AssertRejectedAsync(await _admin.SendAsync(put));
    }

    // 6. 兩個用戶端同時送出第 20 筆，只有一筆成功。
    [Fact]
    public async Task Criterion6_two_clients_racing_for_the_twentieth_only_one_wins()
    {
        await CreateManyAsync(19);
        var token = _admin.DefaultRequestHeaders.Authorization!.Parameter!;
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => CreateAsync(_factory.CreateClient(token))));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        await AssertRejectedAsync(results.Single(r => r.StatusCode != HttpStatusCode.Created));
        Assert.Equal(20, (await StatusAsync()).GetProperty("used").GetInt32());
    }

    // 7. 達上限後，查詢、列印、匯出、備份、修改草稿、過帳既有草稿都正常。
    [Fact]
    public async Task Criterion7_everything_but_new_records_keeps_working_at_the_limit()
    {
        await TurnOffSeparationOfDutiesAsync();
        var ids = await CreateManyAsync(20);
        await AssertRejectedAsync(await CreateAsync());

        // 查詢
        Assert.Equal(20, (await (await _admin.GetAsync(C("/journal-entries"))).ReadJsonAsync()).GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await _admin.GetAsync(C($"/journal-entries/{ids[0]}"))).StatusCode);
        // 修改草稿
        using var put = new HttpRequestMessage(HttpMethod.Put, C($"/journal-entries/{ids[1]}")) { Content = JsonContent.Create(Entry(), options: ApiFactory.Json) };
        put.Headers.TryAddWithoutValidation("If-Match", "1");
        Assert.Equal(HttpStatusCode.OK, (await _admin.SendAsync(put)).StatusCode);
        // 過帳既有草稿
        await PostAsync(ids[2]);
        // 備份、還原到沙盒
        await _admin.PutAsJsonAsync(C("/backup-settings"), new { password = "backup-pass-1" }, ApiFactory.Json);
        var backup = await _admin.PostOkAsync(C("/backups"), new { });
        Assert.Equal(HttpStatusCode.Created, (await _admin.PostAsJsonAsync(C($"/backups/{backup.GetProperty("id").GetGuid()}/restore-sandbox"), new { }, ApiFactory.Json)).StatusCode);
        // 稽核日誌
        Assert.Equal(HttpStatusCode.OK, (await _admin.GetAsync("/api/v1/audit-log")).StatusCode);
        // 報表查詢、列印（PDF）、匯出（Excel）
        Assert.Equal(HttpStatusCode.OK, (await _admin.GetAsync(C("/reports/trial-balance"))).StatusCode);
        var pdf = await _admin.GetAsync(C("/reports/trial-balance?format=pdf"));
        Assert.Equal((HttpStatusCode.OK, "application/pdf"), (pdf.StatusCode, pdf.Content.Headers.ContentType?.MediaType));
        Assert.Equal(HttpStatusCode.OK, (await _admin.GetAsync(C("/reports/balance-sheet?format=xlsx"))).StatusCode);
    }

    // 8 (partly): a licensed edition is not limited and keeps the existing records.
    [Fact]
    public async Task Licensed_edition_has_no_record_limit()
    {
        await CreateManyAsync(20);
        _factory.Edition = Edition.Business;

        Assert.Equal(HttpStatusCode.Created, (await CreateAsync()).StatusCode);
        var s = await StatusAsync();
        Assert.Equal("business", s.GetProperty("edition").GetString());
        Assert.Equal(21, s.GetProperty("used").GetInt32());
        Assert.Equal(JsonValueKind.Null, s.GetProperty("limit").ValueKind);
    }

    // ---------- trial-status and trial.updated ----------

    [Fact]
    public async Task Trial_status_is_for_company_members_only()
    {
        var id = (await _admin.PostOkAsync("/api/v1/users", TestData.User("outsider", "temp-pass-1"))).GetProperty("id").GetGuid();
        var first = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username = "outsider", password = "temp-pass-1" });
        var outsider = _factory.CreateClient(first.GetProperty("accessToken").GetString()!);
        await outsider.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(C("/trial-status"))).StatusCode);

        await _admin.PutAsJsonAsync($"/api/v1/users/{id}/companies/{Cid}", new { roleId = BuiltInRoles.SalesId }, ApiFactory.Json);
        var s = await StatusAsync(outsider);
        Assert.Equal(0, s.GetProperty("used").GetInt32());
        Assert.Equal(20, s.GetProperty("remaining").GetInt32());
    }

    private async Task<HubConnection> ConnectAsync(string accessToken)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_factory.Server.BaseAddress, "hubs/notify"), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                o.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
            })
            .AddJsonProtocol(o => LittleLedger.Api.Infrastructure.JsonSetup.Configure(o.PayloadSerializerOptions))
            .Build();
        await connection.StartAsync();
        return connection;
    }

    [Fact]
    public async Task Creating_and_deleting_broadcasts_trial_updated()
    {
        var token = _admin.DefaultRequestHeaders.Authorization!.Parameter!;
        await using var connection = await ConnectAsync(token);
        var events = System.Threading.Channels.Channel.CreateUnbounded<TrialStatusDto>();
        connection.On<TrialStatusDto>("trial.updated", s => events.Writer.TryWrite(s));
        await connection.InvokeAsync("JoinCompany", Cid);

        var id = (await (await CreateAsync()).ReadJsonAsync()).GetProperty("id").GetGuid();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var created = await events.Reader.ReadAsync(cts.Token);
        Assert.Equal((1, 19), (created.Used, created.Remaining));

        using var del = new HttpRequestMessage(HttpMethod.Delete, C($"/journal-entries/{id}"));
        del.Headers.TryAddWithoutValidation("If-Match", "1");
        await _admin.SendAsync(del);
        var deleted = await events.Reader.ReadAsync(cts.Token);
        Assert.Equal(0, deleted.Used);
    }

    [Fact]
    public async Task Hub_refuses_other_companies_and_anonymous_callers()
    {
        await using var connection = await ConnectAsync(_admin.DefaultRequestHeaders.Authorization!.Parameter!);
        var e = await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("JoinCompany", Guid.NewGuid()));
        Assert.Contains("沒有這家公司的權限", e.Message);

        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("lla_not-a-token"));
    }
}
