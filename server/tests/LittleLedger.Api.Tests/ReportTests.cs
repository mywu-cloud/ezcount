using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

/// <summary>B8 報表: every report balances, and JSON, PDF and Excel carry the same figures.</summary>
public class ReportTests : IAsyncLifetime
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

        await PostedAsync("2026-01-01", "opening", ("1111", "100000.00", null, null), ("3111", null, "100000.00", null));
        await PostedAsync("2026-03-10", "transfer", ("1141", "52500.00", null, _customer), ("4111", null, "50000.00", null), ("2182", null, "2500.00", null));
        await PostedAsync("2026-04-01", "payment", ("6252", "20000.00", null, null), ("1111", null, "20000.00", null));
        await PostedAsync("2026-06-30", "receipt", ("1111", "12.34", null, null), ("7111", null, "12.34", null));
        // A draft is not in any report.
        await _admin.PostOkAsync(C("/journal-entries"), Entry("2026-05-01", "payment", ("6252", "999.00", null, null), ("1111", null, "999.00", null)));
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private string C(string suffix) => $"/api/v1/companies/{Cid}{suffix}";

    private object Entry(string date, string type, params (string Code, string? Debit, string? Credit, Guid? Partner)[] lines) => new
    {
        entryDate = date, entryType = type, memo = "報表測試",
        lines = lines.Select(l => new { accountId = _acct[l.Code], debit = l.Debit, credit = l.Credit, partnerId = l.Partner }).ToArray(),
    };

    private async Task PostedAsync(string date, string type, params (string Code, string? Debit, string? Credit, Guid? Partner)[] lines)
    {
        var id = (await _admin.PostOkAsync(C("/journal-entries"), Entry(date, type, lines))).GetProperty("id").GetGuid();
        foreach (var action in new[] { "submit", "approve", "post" })
            (await _admin.PostAsJsonAsync(C($"/journal-entries/{id}/{action}"), new { }, ApiFactory.Json)).EnsureSuccessStatusCode();
    }

    private async Task<JsonElement> JsonAsync(string query)
    {
        var r = await _admin.GetAsync(C($"/reports/{query}"));
        Assert.True(r.IsSuccessStatusCode, $"{query} → {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.ReadJsonAsync();
    }

    private static string? Cell(JsonElement report, string label, string column)
    {
        var col = report.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()).ToList().IndexOf(column);
        var row = report.GetProperty("rows").EnumerateArray()
            .First(r => r.GetProperty("cells").EnumerateArray().Any(c => c.TryGetProperty("text", out var t) && t.GetString() == label));
        var cell = row.GetProperty("cells")[col];
        return cell.TryGetProperty("amount", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
    }

    [Fact]
    public async Task Trial_balance_balances_and_leaves_out_drafts()
    {
        var tb = await JsonAsync("trial-balance?from=2026-01-01&to=2026-12-31");
        Assert.Equal("trial_balance", tb.GetProperty("name").GetString());
        Assert.Equal("小帳房測試有限公司", tb.GetProperty("companyName").GetString());
        Assert.True(tb.GetProperty("balanced").GetBoolean());
        Assert.Equal("100012.34", Cell(tb, "現金", "debit"));
        Assert.Equal("20000.00", Cell(tb, "現金", "credit"));
        Assert.Equal("80012.34", Cell(tb, "現金", "closeDebit"));
        Assert.Equal("20000.00", Cell(tb, "租金支出", "closeDebit")); // the 999 draft is not posted
        Assert.Equal("172512.34", Cell(tb, "合計", "debit"));
    }

    [Fact]
    public async Task Defaults_to_the_fiscal_year_up_to_today()
    {
        var tb = await JsonAsync("trial-balance");
        Assert.Equal("2026-01-01", tb.GetProperty("from").GetString());
        Assert.Equal("2026-12-05", tb.GetProperty("to").GetString());
    }

    [Fact]
    public async Task Statements_tie_together()
    {
        var income = await JsonAsync("income-statement?from=2026-01-01&to=2026-12-31&compare=previous_year");
        Assert.Equal("30012.34", Cell(income, "本期淨利（淨損）", "amount"));
        Assert.Equal("0.00", Cell(income, "本期淨利（淨損）", "compareAmount"));
        var bs = await JsonAsync("balance-sheet?to=2026-12-31");
        Assert.True(bs.GetProperty("balanced").GetBoolean());
        Assert.Equal("30012.34", Cell(bs, "本期損益", "amount"));
        Assert.Equal("132512.34", Cell(bs, "資產總計", "amount"));
        Assert.Equal("2500.00", Cell(bs, "負債總計", "amount"));
    }

    [Fact]
    public async Task Ledgers_drill_down_to_entries_and_aging_lists_customers()
    {
        var gl = await JsonAsync($"general-ledger?from=2026-01-01&to=2026-12-31&accountId={_acct["1111"]}");
        var march = gl.GetProperty("rows").EnumerateArray().First(r => r.GetProperty("cells")[0].GetProperty("text").GetString() == "115/04");
        Assert.Equal("2026-04-30", march.GetProperty("drillTo").GetString());

        var sl = await JsonAsync($"subsidiary-ledger?from=2026-01-01&to=2026-12-31&accountId={_acct["1141"]}");
        var line = sl.GetProperty("rows").EnumerateArray().Single(r => r.TryGetProperty("entryId", out var e) && e.ValueKind == JsonValueKind.String);
        var entry = await (await _admin.GetAsync(C($"/journal-entries/{line.GetProperty("entryId").GetGuid()}"))).ReadJsonAsync();
        Assert.Equal("2026-03-10", entry.GetProperty("entryDate").GetString());

        var aging = await JsonAsync("ar-aging?to=2026-12-31");
        Assert.Equal("52500.00", Cell(aging, "大成商行", "over90"));
        Assert.Equal("52500.00", Cell(aging, "合計", "total"));
    }

    [Fact]
    public async Task Excel_and_pdf_carry_the_same_figures_and_are_audited()
    {
        var json = await JsonAsync("trial-balance?from=2026-01-01&to=2026-12-31");
        var xlsx = await _admin.GetAsync(C("/reports/trial-balance?from=2026-01-01&to=2026-12-31&format=xlsx"));
        Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
        Assert.Contains("試算表-1150101-1151231.xlsx", xlsx.Content.Headers.ContentDisposition?.FileNameStar ?? "");
        using (var book = new XLWorkbook(await xlsx.Content.ReadAsStreamAsync()))
        {
            var ws = book.Worksheet(1);
            Assert.Equal("小帳房測試有限公司", ws.Cell(1, 1).GetString());
            Assert.Equal("試算表", ws.Cell(2, 1).GetString());
            var rows = json.GetProperty("rows").EnumerateArray().ToList();
            for (var r = 0; r < rows.Count; r++)
            {
                var cells = rows[r].GetProperty("cells").EnumerateArray().ToList();
                for (var c = 0; c < cells.Count; c++)
                {
                    var excel = ws.Cell(6 + r, c + 1);
                    if (cells[c].TryGetProperty("amount", out var a) && a.ValueKind == JsonValueKind.String)
                        Assert.Equal(decimal.Parse(a.GetString()!, System.Globalization.CultureInfo.InvariantCulture), excel.GetValue<decimal>());
                    else if (cells[c].TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                        Assert.Equal(t.GetString(), excel.GetString());
                }
            }
            Assert.Equal("#,##0.00;(#,##0.00)", ws.Cell(6, 5).Style.NumberFormat.Format);
        }

        var pdf = await _admin.GetAsync(C("/reports/income-statement?from=2026-01-01&to=2026-12-31&format=pdf"));
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        var bytes = await pdf.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));

        var log = await (await _admin.GetAsync($"/api/v1/audit-log?companyId={Cid}&entity=report")).ReadJsonAsync();
        var exports = log.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("action").GetString() == "export").ToList();
        Assert.Equal(2, exports.Count);
    }

    [Fact]
    public async Task Bad_requests_and_missing_export_right()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.GetAsync(C("/reports/cash-flow"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.GetAsync(C("/reports/trial-balance?compare=last_decade"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.GetAsync(C("/reports/trial-balance?format=docx"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.GetAsync(C("/reports/trial-balance?from=2026-05-01&to=2026-04-01"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await _admin.GetAsync(C($"/reports/subsidiary-ledger?accountId={Guid.NewGuid()}"))).StatusCode);

        var role = (await _admin.PostOkAsync("/api/v1/roles", new { name = "只看報表", permissions = new[] { new { module = "report", action = "view" } } }))
            .GetProperty("id").GetGuid();
        var id = (await _admin.PostOkAsync("/api/v1/users", TestData.User("viewer", "temp-pass-1"))).GetProperty("id").GetGuid();
        (await _admin.PutAsJsonAsync($"/api/v1/users/{id}/companies/{Cid}", new { roleId = role }, ApiFactory.Json)).EnsureSuccessStatusCode();
        var first = await _factory.CreateClient().PostOkAsync("/api/v1/auth/login", new { username = "viewer", password = "temp-pass-1" });
        var viewer = _factory.CreateClient(first.GetProperty("accessToken").GetString()!);
        await viewer.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "temp-pass-1", newPassword = "final-pass-1" }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(C("/reports/balance-sheet"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(C("/reports/balance-sheet?format=pdf"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(C("/reports/balance-sheet?format=xlsx"))).StatusCode);
    }

    // ---------- B9 首頁儀表板 ----------

    [Fact]
    public async Task Dashboard_figures_agree_with_the_reports()
    {
        var march = await (await _admin.GetAsync(C("/dashboard?month=2026-03"))).ReadJsonAsync();
        var income = await JsonAsync("income-statement?from=2026-03-01&to=2026-03-31");
        var current = march.GetProperty("current");
        Assert.Equal("50000.00", current.GetProperty("income").GetString());
        Assert.Equal("0.00", current.GetProperty("expense").GetString());
        Assert.Equal(Cell(income, "本期淨利（淨損）", "amount"), current.GetProperty("net").GetString());
        Assert.Equal("2026-03-31", march.GetProperty("asOf").GetString());

        var now = await (await _admin.GetAsync(C("/dashboard"))).ReadJsonAsync();
        Assert.Equal("2026-12", now.GetProperty("month").GetString());
        var aging = await JsonAsync("ar-aging?to=2026-12-05");
        var receivables = now.GetProperty("receivables");
        Assert.Equal(Cell(aging, "合計", "total"), receivables.GetProperty("total").GetString());
        Assert.Equal("52500.00", receivables.GetProperty("overdue").GetString());
        Assert.Equal(1, receivables.GetProperty("overdueCustomers").GetInt32());
        Assert.Equal(6, now.GetProperty("trend").GetArrayLength());
        Assert.Equal("2026-07", now.GetProperty("trend")[0].GetProperty("month").GetString());
        var vat = now.GetProperty("vat");
        Assert.Equal(("2026-11-01", "0.00"), (vat.GetProperty("periodFrom").GetString(), vat.GetProperty("payable").GetString()));

        var todos = now.GetProperty("todos").EnumerateArray().ToDictionary(t => t.GetProperty("kind").GetString()!);
        Assert.Equal(1, todos["drafts"].GetProperty("count").GetInt32());
        Assert.Equal(1, todos["receivables_overdue"].GetProperty("count").GetInt32());
        Assert.Equal((11, "2026-01"), (todos["periods_open"].GetProperty("count").GetInt32(), todos["periods_open"].GetProperty("period").GetString()));
        Assert.False(todos.ContainsKey("to_approve"));

        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.GetAsync(C("/dashboard?month=2026-13"))).StatusCode);
    }

    // ---------- T4 試用版浮水印（驗收 10）----------

    private async Task<string> PdfTextAsync(string query)
    {
        var r = await _admin.GetAsync(C($"/reports/{query}&format=pdf"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(await r.Content.ReadAsByteArrayAsync());
        // NFKC: the font's ToUnicode table maps some characters to Kangxi radicals (⼩ for 小).
        return string.Join("\n", pdf.GetPages().Select(p => string.Concat(p.GetWords().Select(w => w.Text))))
            .Normalize(System.Text.NormalizationForm.FormKC);
    }

    [Fact]
    public async Task Criterion10_trial_pdfs_carry_the_watermark_and_licensed_ones_do_not()
    {
        // A ledger long enough for two pages: the mark is on every page (made as a licensed edition,
        // since 60 entries are more than the trial allows; then back to the trial).
        _factory.Edition = LittleLedger.Core.Domain.Edition.Business;
        for (var i = 0; i < 60; i++)
            await PostedAsync("2026-07-01", "payment", ("6252", "10.00", null, null), ("1111", null, "10.00", null));
        _factory.Edition = LittleLedger.Core.Domain.Edition.Trial;
        var trial = await PdfTextAsync($"subsidiary-ledger?from=2026-01-01&to=2026-12-31&accountId={_acct["1111"]}");
        var pages = trial.Split('\n');
        Assert.True(pages.Length >= 2, $"expected several pages, got {pages.Length}");
        Assert.All(pages, p => Assert.Contains("小帳房試用版", p));
        Assert.Contains("現金", trial); // the report itself is still there

        _factory.Edition = LittleLedger.Core.Domain.Edition.Business;
        var licensed = await PdfTextAsync("trial-balance?from=2026-01-01&to=2026-12-31");
        Assert.DoesNotContain("試用版", licensed);
        Assert.Contains("試算表", licensed);
    }
}
