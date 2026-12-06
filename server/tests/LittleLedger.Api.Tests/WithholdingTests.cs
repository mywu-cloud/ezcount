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
        string name = "林會計師", string method = "bank") => new
    {
        incomeType = type, payeeName = name, payeeId = id, payeeAddress = "臺北市中正區重慶南路一段 2 號", payDate, gross,
        paymentMethod = method, detailCode = "90", note = "11 月記帳服務",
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
}
