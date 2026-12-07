using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class WithholdingTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;
    private Guid Cid => _factory.CompanyId;

    public async Task InitializeAsync()
    {
        _admin = await _factory.CreateAdminClientAsync();
        await _admin.PostOkAsync(C("/accounts/import-template"), new { template = "company" });
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        (await db.Companies.FirstAsync(c => c.Id == Cid)).EnforceSeparationOfDuties = false;
        await db.SaveChangesAsync();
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

    private static object Payment(string type = "professional", string gross = "30000", string payDate = "2026-12-05", string id = "A123456789",
        string name = "林會計師", string method = "bank", string? detail = null) => new
    {
        incomeType = type, payeeName = name, payeeId = id, payeeAddress = "臺北市中正區重慶南路一段 2 號", payDate, gross,
        paymentMethod = method, detailCode = detail ?? DefaultDetail(type), note = "11 月記帳服務",
    };

    private static string? DefaultDetail(string type) => type switch
    {
        "professional" => "11",
        "royalty" => "98",
        "rent" => "A01010000001",
        "other" => "8Z",
        _ => null,
    };

    [Fact]
    public async Task A_payment_withholds_tax_and_nhi_and_books_the_liabilities()
    {
        var before = await TrialUsedAsync();
        var w = await _admin.PostOkAsync(C("/withholdings"), Payment());
        Assert.Equal(("9A", "3000.00", "633.00", "26367.00"),
            (w.GetProperty("formatCode").GetString(), w.GetProperty("tax").GetString(), w.GetProperty("nhi").GetString(), w.GetProperty("net").GetString()));
        Assert.Equal("A12****789", w.GetProperty("payeeIdMasked").GetString());
        Assert.Equal("P2026120001", w.GetProperty("docNo").GetString());
        Assert.Equal("posted", w.GetProperty("status").GetString());
        Assert.Equal(("2026-12", "2026-12"), (w.GetProperty("periodFrom").GetString(), w.GetProperty("periodTo").GetString()));
        Assert.Equal(before + 1, await TrialUsedAsync());

        var entry = await (await _admin.GetAsync(C($"/journal-entries/{w.GetProperty("entryId").GetGuid()}"))).ReadJsonAsync();
        var lines = entry.GetProperty("lines").EnumerateArray()
            .Select(l => $"{l.GetProperty("accountName").GetString()} {decimal.Parse(l.GetProperty("debit").GetString()!):0}/{decimal.Parse(l.GetProperty("credit").GetString()!):0}")
            .ToList();
        Assert.Equal(["勞務費 30000/0", "代扣所得稅 0/3000", "代扣二代健保補充保費 0/633", "銀行存款 0/26367"], lines);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var audit = await db.AuditLog.Where(a => a.Entity == "document").Select(a => a.After).ToListAsync();
        Assert.DoesNotContain(audit, a => a != null && a.Contains("A123456789"));
    }

    [Fact]
    public async Task Calculation_preview_uses_the_parameters_of_the_payment_date()
    {
        var r = await _admin.PostOkAsync(C("/withholdings/calculate"), new { incomeType = "salary_non_fixed", gross = "90501", payDate = "2026-03-01" });
        Assert.Equal(("4525.00", "1910.00", "84066.00"), (r.GetProperty("tax").GetString(), r.GetProperty("nhi").GetString(), r.GetProperty("net").GetString()));
        Assert.Equal("薪資支出", r.GetProperty("expenseAccountName").GetString());
        // In 2025 the 起扣標準 was 88,501, so 90,000 was already withheld.
        var y2025 = await _admin.PostOkAsync(C("/withholdings/calculate"), new { incomeType = "salary_non_fixed", gross = "90000", payDate = "2025-06-01" });
        Assert.Equal("4500.00", y2025.GetProperty("tax").GetString());
        // No parameters before 2025: refuse rather than guess (CLAUDE.md rule 7).
        var old = await _admin.PostAsJsonAsync(C("/withholdings/calculate"), new { incomeType = "rent", gross = "30000", payDate = "2020-01-01" }, ApiFactory.Json);
        Assert.Equal("TAX_PARAM_MISSING", await CodeOf(old));
    }

    [Fact]
    public async Task Invalid_payees_are_refused()
    {
        var badId = await _admin.PostAsJsonAsync(C("/withholdings"), Payment(id: "A123456788"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, badId.StatusCode);
        Assert.Contains("檢查碼", (await badId.ReadJsonAsync()).GetProperty("errors").GetProperty("payeeId")[0].GetString());
        var card = await _admin.PostAsJsonAsync(C("/withholdings"), Payment(method: "credit_card"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, card.StatusCode);
        var cents = await _admin.PostAsJsonAsync(C("/withholdings"), Payment(gross: "100.50"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cents.StatusCode);
        var period = await _admin.PostAsJsonAsync(C("/withholdings"), new
        {
            incomeType = "rent", payeeName = "王房東", payeeId = "A123456789", payeeAddress = "高雄市", payDate = "2026-12-05", gross = "25000",
            paymentMethod = "cash", periodFrom = "2025-12", periodTo = "2026-12",
        }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, period.StatusCode);
    }

    [Fact]
    public async Task Yearly_summary_per_payee_excludes_void_payments()
    {
        await _admin.PostOkAsync(C("/withholdings"), Payment(type: "rent", gross: "25000", name: "王房東", id: "F131104093", method: "cash"));
        await _admin.PostOkAsync(C("/withholdings"), Payment(type: "rent", gross: "25000", name: "王房東", id: "F131104093", method: "cash", payDate: "2026-11-05"));
        var voided = await _admin.PostOkAsync(C("/withholdings"), Payment());
        var v = await _admin.PostOkAsync(C($"/withholdings/{voided.GetProperty("id").GetGuid()}/void"), new { reason = "重複付款" });
        Assert.Equal("void", v.GetProperty("status").GetString());

        var summary = await (await _admin.GetAsync(C("/withholdings/summary?year=2026"))).ReadJsonAsync();
        var rows = summary.GetProperty("rows");
        Assert.Single(rows.EnumerateArray());
        Assert.Equal(("51", 2, "50000.00", "5000.00", "1056.00"),
            (rows[0].GetProperty("formatCode").GetString(), rows[0].GetProperty("payments").GetInt32(), rows[0].GetProperty("gross").GetString(),
             rows[0].GetProperty("tax").GetString(), rows[0].GetProperty("nhi").GetString()));
        Assert.Equal(3, (await (await _admin.GetAsync(C("/withholdings?year=2026"))).ReadJsonAsync()).GetArrayLength());
        Assert.Empty((await (await _admin.GetAsync(C("/withholdings?year=2025"))).ReadJsonAsync()).EnumerateArray());
    }

    [Fact]
    public async Task Pending_payments_can_be_deleted_and_release_the_slot()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
            (await db.Companies.FirstAsync(c => c.Id == Cid)).EnforceSeparationOfDuties = true;
            await db.SaveChangesAsync();
        }
        var w = await _admin.PostOkAsync(C("/withholdings"), Payment(type: "other", gross: "5000", method: "cash"));
        Assert.Equal("pending", w.GetProperty("status").GetString());
        Assert.Equal("0.00", w.GetProperty("tax").GetString());
        var used = await TrialUsedAsync();
        using var delete = new HttpRequestMessage(HttpMethod.Delete, C($"/withholdings/{w.GetProperty("id").GetGuid()}"));
        delete.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.SendAsync(delete)).StatusCode);
        Assert.Equal(used - 1, await TrialUsedAsync());
    }

    [Fact]
    public async Task Detail_codes_are_checked_per_income_type_and_can_be_corrected_later()
    {
        var missing = await _admin.PostAsJsonAsync(C("/withholdings"), Payment(type: "rent", detail: "123"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("房屋稅籍編號", (await missing.ReadJsonAsync()).GetProperty("errors").GetProperty("detailCode")[0].GetString());

        var codes = await (await _admin.GetAsync(C("/withholdings/codes"))).ReadJsonAsync();
        Assert.Contains(codes.GetProperty("taxOffices").EnumerateArray(), o => o.GetProperty("code").GetString() == "E02");

        var w = await _admin.PostOkAsync(C("/withholdings"), Payment());
        var id = w.GetProperty("id").GetGuid();
        using var put = new HttpRequestMessage(HttpMethod.Put, C($"/withholdings/{id}/filing-info"))
        {
            Content = JsonContent.Create(new { detailCode = "19", payeeAddress = "高雄市新興區中正四路 1 號" }, options: ApiFactory.Json),
        };
        put.Headers.TryAddWithoutValidation("If-Match", $"\"{w.GetProperty("version").GetInt32()}\"");
        var updated = await (await _admin.SendAsync(put)).ReadJsonAsync();
        Assert.Equal(("19", "高雄市新興區中正四路 1 號"), (updated.GetProperty("detailCode").GetString(), updated.GetProperty("payeeAddress").GetString()));
        Assert.Equal("posted", updated.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Year_end_media_file_lists_every_payee_in_the_mof_format()
    {
        await _admin.PostOkAsync(C("/withholdings"), Payment());
        await _admin.PostOkAsync(C("/withholdings"), Payment(type: "rent", gross: "25000", name: "王房東", id: "F131104093", method: "cash"));
        object Request(string office = "E02") => new
        {
            year = 2026, taxOfficeCode = office, contactName = "陳會計", contactPhone = "07-1234567", issueMethod = "electronic",
        };

        // The company has no address yet, and the tax office is wrong: both are reported together.
        var bad = await _admin.PostAsJsonAsync(C("/withholdings/media-file"), Request("Z99"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        var problems = (await bad.ReadJsonAsync()).GetProperty("problems").EnumerateArray().Select(p => p.GetProperty("field").GetString()).ToList();
        Assert.Contains("taxOfficeCode", problems);
        Assert.Contains("companyAddress", problems);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
            (await db.Companies.FirstAsync(c => c.Id == Cid)).Address = "高雄市新興區中正四路 1 號";
            await db.SaveChangesAsync();
        }
        var ok = await _admin.PostAsJsonAsync(C("/withholdings/media-file"), Request(), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("22099131.115.U8", ok.Content.Headers.ContentDisposition?.FileNameStar ?? ok.Content.Headers.ContentDisposition?.FileName);
        var lines = (await ok.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length); // 9A + 51 slips, two 申報書, the filer
        Assert.StartsWith("E02|00000000|22099131||9A|A123456789|0|30000|3000|27000|11|", lines[0]);
        Assert.StartsWith("E02|00000001|22099131||51|F131104093|0|25000|2500|22500|A01010000001|", lines[1]);
        Assert.StartsWith("E02||22099131|1|小帳房測試有限公司|", lines[^1]);

        using var scope2 = _factory.Services.CreateScope();
        var audit = await scope2.ServiceProvider.GetRequiredService<SystemDbContext>().AuditLog
            .Where(a => a.Action == "export" && a.Entity == "withholding_media").Select(a => a.After).ToListAsync();
        Assert.Single(audit);
        Assert.DoesNotContain("A123456789", audit[0]);
    }
}
