using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LittleLedger.Core.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class BankTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;
    private Dictionary<string, Guid> _acct = null!;
    private Guid _bank;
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
        _bank = (await _admin.PostOkAsync(C("/bank-accounts"), new { name = "台銀活存", bankCode = "004", accountNo = "123-45-678901" })).GetProperty("id").GetGuid();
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

    private async Task<JsonElement> ImportAsync(string csv, Encoding? encoding = null)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent((encoding ?? Encoding.UTF8).GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "statement.csv");
        var r = await _admin.PostAsync(C($"/bank-accounts/{_bank}/statements"), form);
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        return await r.ReadJsonAsync();
    }

    private async Task<JsonElement[]> LinesAsync(bool unmatched = false) =>
        (await (await _admin.GetAsync(C($"/bank-accounts/{_bank}/statement-lines{(unmatched ? "?unmatched=true" : "")}"))).ReadJsonAsync()).EnumerateArray().ToArray();

    private object Card(string kind = "expense", string amount = "25000.00", string date = "2026-12-03", Guid? line = null, Guid? bank = null) => new
    {
        kind, date, categoryCode = kind == "expense" ? "rent" : "sales", paymentMethod = "bank", amount,
        bankAccountId = bank ?? _bank, statementLineId = line,
    };

    private const string Statement = """
        交易日期,摘要,支出金額,存入金額,餘額
        115/12/05,房租,"25,000",,"75,000"
        115/12/06,貨款,,"30,000","105,000"
        115/12/06,手續費,15,,"104,985"
        合計,,,,
        """;

    [Fact]
    public async Task Bank_accounts_are_masked_and_only_sensitive_roles_see_the_number()
    {
        var list = await (await _admin.GetAsync(C("/bank-accounts"))).ReadJsonAsync();
        Assert.Equal("****8901", list[0].GetProperty("accountNoMasked").GetString());
        Assert.Equal(JsonValueKind.Null, list[0].GetProperty("accountNo").ValueKind);
        Assert.Equal("1113", list[0].GetProperty("accountCode").GetString());

        var full = await (await _admin.GetAsync(C($"/bank-accounts/{_bank}"))).ReadJsonAsync();
        Assert.Equal("12345678901", full.GetProperty("accountNo").GetString());
        var accountant = await UserAsync("acc1", BuiltInRoles.AccountantId);
        var masked = await (await accountant.GetAsync(C($"/bank-accounts/{_bank}"))).ReadJsonAsync();
        Assert.Equal(JsonValueKind.Null, masked.GetProperty("accountNo").ValueKind);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var audit = await db.AuditLog.Where(a => a.Entity == "bank_account").Select(a => a.After).ToListAsync();
        Assert.DoesNotContain(audit, a => a != null && a.Contains("678901"));

        var dup = await _admin.PostAsJsonAsync(C("/bank-accounts"), new { name = "重複", bankCode = "004", accountNo = "12345678901" }, ApiFactory.Json);
        Assert.Equal("BANK_ACCOUNT_DUPLICATE", await CodeOf(dup));
        var bad = await _admin.PostAsJsonAsync(C("/bank-accounts"), new { name = "x", bankCode = "4", accountNo = "12" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var notAsset = await _admin.PostAsJsonAsync(C("/bank-accounts"), new { name = "x", bankCode = "812", accountNo = "99998888", accountId = _acct["4111"] }, ApiFactory.Json);
        Assert.Equal("INVALID_ACCOUNT", await CodeOf(notAsset));
    }

    // ---------- B5 acceptance ----------

    [Fact]
    public async Task Imported_lines_do_not_count_but_documents_created_from_them_do()
    {
        var before = await TrialUsedAsync();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var result = await ImportAsync(Statement, Encoding.GetEncoding(950));
        Assert.Equal(3, result.GetProperty("imported").GetInt32());
        Assert.Single(result.GetProperty("problems").EnumerateArray());
        Assert.Equal(before, await TrialUsedAsync());

        // Importing the same file again adds nothing.
        var again = await ImportAsync(Statement);
        Assert.Equal((0, 3), (again.GetProperty("imported").GetInt32(), again.GetProperty("duplicates").GetInt32()));

        // 一鍵建立: an expense card from the 手續費 line.
        var fee = (await LinesAsync()).Single(l => l.GetProperty("description").GetString() == "手續費");
        Assert.Equal("-15.00", fee.GetProperty("amount").GetString());
        var card = await _admin.PostOkAsync(C("/quick-entries"), Card(amount: "15.00", date: "2026-12-06", line: fee.GetProperty("id").GetGuid()));
        Assert.Equal(before + 1, await TrialUsedAsync());
        var matched = (await LinesAsync()).Single(l => l.GetProperty("description").GetString() == "手續費");
        Assert.Equal(card.GetProperty("docNo").GetString(), matched.GetProperty("matchedDocNo").GetString());
        Assert.Equal("quick_entry", matched.GetProperty("matchedDocType").GetString());
        Assert.Equal(_bank, card.GetProperty("bankAccountId").GetGuid());

        // The line is taken now; a wrong amount is refused.
        var twice = await _admin.PostAsJsonAsync(C("/quick-entries"), Card(amount: "15.00", line: fee.GetProperty("id").GetGuid()), ApiFactory.Json);
        Assert.Equal("STATEMENT_LINE_MATCHED", await CodeOf(twice));
        var rent = (await LinesAsync()).Single(l => l.GetProperty("description").GetString() == "房租");
        var wrong = await _admin.PostAsJsonAsync(C("/quick-entries"), Card(amount: "2500.00", line: rent.GetProperty("id").GetGuid()), ApiFactory.Json);
        Assert.Equal("STATEMENT_AMOUNT_MISMATCH", await CodeOf(wrong));
        var income = await _admin.PostAsJsonAsync(C("/quick-entries"), Card(kind: "income", line: rent.GetProperty("id").GetGuid()), ApiFactory.Json);
        Assert.Equal("STATEMENT_AMOUNT_MISMATCH", await CodeOf(income));
        Assert.Equal(before + 1, await TrialUsedAsync());
    }

    [Fact]
    public async Task Auto_matching_pairs_equal_amounts_within_three_days()
    {
        // Recorded before the statement arrives: 12/03 is 2 days before the 12/05 line.
        var rent = await _admin.PostOkAsync(C("/quick-entries"), Card(date: "2026-12-03"));
        // Without naming the bank account it is booked to 銀行存款, which this account uses too.
        await _admin.PostOkAsync(C("/quick-entries"), new { kind = "income", date = "2026-12-01", categoryCode = "sales", paymentMethod = "bank", amount = "30000.00" });

        var result = await ImportAsync(Statement);
        Assert.Equal(1, result.GetProperty("matched").GetInt32()); // the 12/01 income is 5 days off
        var rentLine = (await LinesAsync()).Single(l => l.GetProperty("description").GetString() == "房租");
        Assert.Equal(rent.GetProperty("id").GetGuid(), rentLine.GetProperty("matchedDocumentId").GetGuid());
        Assert.Equal(2, (await LinesAsync(unmatched: true)).Length);

        // Manual match ignores the date; unmatching frees both sides again.
        var cards = await (await _admin.GetAsync(C("/quick-entries"))).ReadJsonAsync();
        var incomeCard = cards.EnumerateArray().Single(c => c.GetProperty("kind").GetString() == "income").GetProperty("id").GetGuid();
        var deposit = (await LinesAsync()).Single(l => l.GetProperty("description").GetString() == "貨款").GetProperty("id").GetGuid();
        var r = await _admin.PostAsJsonAsync(C($"/bank-accounts/{_bank}/statement-lines/{deposit}/match"), new { documentId = incomeCard }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        var feeLine = (await LinesAsync()).Single(l => l.GetProperty("description").GetString() == "手續費").GetProperty("id").GetGuid();
        var mismatch = await _admin.PostAsJsonAsync(C($"/bank-accounts/{_bank}/statement-lines/{feeLine}/match"), new { documentId = rent.GetProperty("id").GetGuid() }, ApiFactory.Json);
        Assert.Equal("DOCUMENT_NOT_MATCHABLE", await CodeOf(mismatch)); // already matched to 房租

        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync(C($"/bank-accounts/{_bank}/statement-lines/{rentLine.GetProperty("id").GetGuid()}/match"))).StatusCode);
        var rematch = await (await _admin.PostAsJsonAsync(C($"/bank-accounts/{_bank}/match"), new { }, ApiFactory.Json)).ReadJsonAsync();
        Assert.Equal(1, rematch.GetProperty("matched").GetInt32());

        // Only the 手續費 line is left without a document.
        Assert.Single(await LinesAsync(unmatched: true));
    }

    [Fact]
    public async Task A_receipt_from_a_statement_line_books_to_the_bank_account()
    {
        // A second bank account booked to its own ledger account.
        var acct = await _admin.PostOkAsync(C("/accounts"), new { code = "1119", name = "銀行存款－玉山", category = "asset", parentId = _acct["111"], isPostable = true, normalSide = "debit" });
        var esun = (await _admin.PostOkAsync(C("/bank-accounts"), new { name = "玉山", bankCode = "808", accountNo = "0987654321", accountId = acct.GetProperty("id").GetGuid() }))
            .GetProperty("id").GetGuid();
        var customer = (await _admin.PostOkAsync(C("/partners"), new { kind = "customer", name = "大成商行" })).GetProperty("id").GetGuid();
        var sale = await _admin.PostOkAsync(C("/journal-entries"), new
        {
            entryDate = "2026-12-01", entryType = "transfer",
            lines = new object[] { new { accountId = _acct["1141"], debit = "30000.00", partnerId = customer }, new { accountId = _acct["4111"], credit = "30000.00" } },
        });
        foreach (var a in new[] { "submit", "approve", "post" })
            (await _admin.PostAsJsonAsync(C($"/journal-entries/{sale.GetProperty("id").GetGuid()}/{a}"), new { }, ApiFactory.Json)).EnsureSuccessStatusCode();
        var item = (await (await _admin.GetAsync(C("/receivables"))).ReadJsonAsync())[0].GetProperty("lineId").GetGuid();

        _bank = esun;
        await ImportAsync("日期,摘要,金額\n115/12/06,大成匯款,30000\n");
        var line = (await LinesAsync())[0].GetProperty("id").GetGuid();
        var receipt = await _admin.PostOkAsync(C("/receipts"), new
        {
            partnerId = customer, date = "2026-12-06", paymentMethod = "bank", bankAccountId = esun, statementLineId = line,
            allocations = new[] { new { lineId = item, amount = "30000.00" } },
        });
        Assert.Equal(receipt.GetProperty("docNo").GetString(), (await LinesAsync())[0].GetProperty("matchedDocNo").GetString());
        var id = receipt.GetProperty("id").GetGuid();
        foreach (var a in new[] { "submit", "approve", "post" })
            (await _admin.PostAsJsonAsync(C($"/receipts/{id}/{a}"), new { }, ApiFactory.Json)).EnsureSuccessStatusCode();
        var posted = await (await _admin.GetAsync(C($"/receipts/{id}"))).ReadJsonAsync();
        var entry = await (await _admin.GetAsync(C($"/journal-entries/{posted.GetProperty("entryId").GetGuid()}"))).ReadJsonAsync();
        Assert.Equal("1119", entry.GetProperty("lines")[0].GetProperty("accountCode").GetString());
    }

    [Fact]
    public async Task Bad_files_are_explained()
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("a,b\n1,2")), "file", "x.csv");
        var r = await _admin.PostAsync(C($"/bank-accounts/{_bank}/statements"), form);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        Assert.Contains("找不到標題列", (await r.ReadJsonAsync()).GetProperty("detail").GetString());
        var none = await _admin.PostAsync(C($"/bank-accounts/{_bank}/statements"), new StringContent("x"));
        Assert.Equal("FILE_REQUIRED", await CodeOf(none));
    }

    private async Task<HttpClient> UserAsync(string username, Guid role)
    {
        var id = (await _admin.PostOkAsync("/api/v1/users", TestData.User(username, "temp-pass-1"))).GetProperty("id").GetGuid();
        (await _admin.PutAsJsonAsync($"/api/v1/users/{id}/companies/{Cid}", new { roleId = role }, ApiFactory.Json)).EnsureSuccessStatusCode();
        var first = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username, password = "temp-pass-1" });
        var client = _factory.CreateClient(first.GetProperty("accessToken").GetString()!);
        await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }, ApiFactory.Json);
        return client;
    }
}
