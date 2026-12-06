using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using LittleLedger.Core.Security;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

public class QuickEntryTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;
    private Guid Cid => _factory.CompanyId;

    public async Task InitializeAsync()
    {
        _admin = await _factory.CreateAdminClientAsync();
        await _admin.PostOkAsync(C("/accounts/import-template"), new { template = "company" });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private string C(string suffix) => $"/api/v1/companies/{Cid}{suffix}";

    private static object Card(string kind = "expense", string? category = "rent", string method = "bank", string? to = null,
        string amount = "25000.00", string date = "2026-12-05", bool invoice = false, string? invoiceNo = null) => new
    {
        kind, date, categoryCode = category, paymentMethod = method, toPaymentMethod = to, amount,
        counterpartyName = "房東王先生", note = "12 月", hasInvoice = invoice, invoiceNo,
    };

    private Task<JsonElement> CreateAsync(object? card = null, HttpClient? client = null) =>
        (client ?? _admin).PostOkAsync(C("/quick-entries"), card ?? Card());

    private async Task<HttpResponseMessage> PostAsync(object card) => await _admin.PostAsJsonAsync(C("/quick-entries"), card, ApiFactory.Json);

    private async Task<int> TrialUsedAsync() =>
        (await (await _admin.GetAsync(C("/trial-status"))).ReadJsonAsync()).GetProperty("used").GetInt32();

    private static async Task<string?> CodeOf(HttpResponseMessage r) => (await r.ReadJsonAsync()).GetProperty("code").GetString();

    private static string Lines(JsonElement dto) => string.Join(" / ", dto.GetProperty("lines").EnumerateArray().Select(l =>
        $"{(l.GetProperty("side").GetString() == "debit" ? "借" : "貸")} {l.GetProperty("accountName").GetString()} {l.GetProperty("amount").GetString()}"));

    private async Task TurnOffSeparationOfDutiesAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var company = await db.Companies.FirstAsync(c => c.Id == Cid);
        company.EnforceSeparationOfDuties = false;
        await db.SaveChangesAsync();
    }

    // ---------- B3 acceptance ----------

    [Fact]
    public async Task Rent_paid_from_the_bank_debits_rent_and_credits_the_bank_and_counts_once()
    {
        await TurnOffSeparationOfDutiesAsync();
        var card = await CreateAsync();

        Assert.Equal("借 租金支出 25000.00 / 貸 銀行存款 25000.00", Lines(card));
        Assert.Equal("Q2026120001", card.GetProperty("docNo").GetString());
        Assert.Equal("posted", card.GetProperty("status").GetString());
        Assert.Equal("2026120001", card.GetProperty("entryNo").GetString());
        Assert.Equal("店面租金", card.GetProperty("categoryLabel").GetString());
        // T1 criterion 4: the card is 1 record even though it also made a journal entry.
        Assert.Equal(1, await TrialUsedAsync());

        var entryId = card.GetProperty("entryId").GetGuid();
        var entry = await (await _admin.GetAsync(C($"/journal-entries/{entryId}"))).ReadJsonAsync();
        Assert.Equal("payment", entry.GetProperty("entryType").GetString());
        Assert.Equal("店面租金（房東王先生） 12 月", entry.GetProperty("memo").GetString());
        Assert.Equal(["6252", "1113"], entry.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("accountCode").GetString()));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var audit = await db.AuditLog.Where(a => a.Entity == "document" || a.Entity == "journal_entry").OrderBy(a => a.Id)
            .Select(a => a.Entity + "." + a.Action).ToListAsync();
        Assert.Equal(["document.create", "journal_entry.post"], audit);
    }

    [Fact]
    public async Task Income_by_card_and_transfers_use_the_mapped_accounts()
    {
        await TurnOffSeparationOfDutiesAsync();
        var income = await CreateAsync(Card(kind: "income", category: "service", method: "credit_card", amount: "3000"));
        Assert.Equal("借 應收帳款－信用卡 3000.00 / 貸 勞務收入 3000.00", Lines(income));
        var transfer = await CreateAsync(Card(kind: "transfer", category: "rent", method: "cash", to: "bank", amount: "5000.00"));
        Assert.Equal("借 銀行存款 5000.00 / 貸 現金 5000.00", Lines(transfer));
        Assert.Equal(JsonValueKind.Null, transfer.GetProperty("categoryCode").ValueKind);
        Assert.Equal("Q2026120002", transfer.GetProperty("docNo").GetString());
        Assert.Equal(2, await TrialUsedAsync());
    }

    [Fact]
    public async Task With_separation_of_duties_the_entry_waits_for_approval_and_can_be_deleted()
    {
        var card = await CreateAsync();
        Assert.Equal("pending", card.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, card.GetProperty("entryNo").ValueKind);
        Assert.Equal(1, await TrialUsedAsync());

        // The generated entry cannot be returned to draft and edited behind the card's back.
        var entryId = card.GetProperty("entryId").GetGuid();
        var back = await _admin.PostAsJsonAsync(C($"/journal-entries/{entryId}/return"), new { }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, back.StatusCode);
        Assert.Equal("ENTRY_FROM_DOCUMENT", await CodeOf(back));

        var id = card.GetProperty("id").GetGuid();
        var delete = new HttpRequestMessage(HttpMethod.Delete, C($"/quick-entries/{id}"));
        delete.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.SendAsync(delete)).StatusCode);
        Assert.Equal(0, await TrialUsedAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync(C($"/journal-entries/{entryId}"))).StatusCode);
    }

    [Fact]
    public async Task Approving_in_the_journal_updates_the_card_and_voiding_keeps_the_record()
    {
        var card = await CreateAsync();
        var id = card.GetProperty("id").GetGuid();
        var entryId = card.GetProperty("entryId").GetGuid();
        var accountant = await UserAsync("chief1", BuiltInRoles.ChiefAccountantId);
        (await accountant.PostAsJsonAsync(C($"/journal-entries/{entryId}/approve"), new { }, ApiFactory.Json)).EnsureSuccessStatusCode();
        (await _admin.PostAsJsonAsync(C($"/journal-entries/{entryId}/post"), new { }, ApiFactory.Json)).EnsureSuccessStatusCode();
        var now = await (await _admin.GetAsync(C($"/quick-entries/{id}"))).ReadJsonAsync();
        Assert.Equal("posted", now.GetProperty("status").GetString());

        var delete = new HttpRequestMessage(HttpMethod.Delete, C($"/quick-entries/{id}"));
        delete.Headers.TryAddWithoutValidation("If-Match", $"\"{now.GetProperty("version").GetInt32()}\"");
        var refused = await _admin.SendAsync(delete);
        Assert.Equal("QUICK_ENTRY_NOT_DELETABLE", await CodeOf(refused));

        var noReason = await _admin.PostAsJsonAsync(C($"/quick-entries/{id}/void"), new { }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        var voided = await _admin.PostOkAsync(C($"/quick-entries/{id}/void"), new { reason = "金額打錯" });
        Assert.Equal("void", voided.GetProperty("status").GetString());
        var entry = await (await _admin.GetAsync(C($"/journal-entries/{entryId}"))).ReadJsonAsync();
        Assert.Equal("void", entry.GetProperty("status").GetString());
        Assert.Equal("2026120001", entry.GetProperty("entryNo").GetString());
        Assert.Equal(1, await TrialUsedAsync()); // voiding does not release the slot
    }

    [Fact]
    public async Task Invalid_cards_are_rejected_with_clear_messages()
    {
        var noCategory = await PostAsync(Card(category: null));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noCategory.StatusCode);
        Assert.Equal("INVALID_QUICK_ENTRY", await CodeOf(noCategory));

        var badInvoice = await PostAsync(Card(invoice: true, invoiceNo: "12345678"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badInvoice.StatusCode);
        var goodInvoice = await CreateAsync(Card(invoice: true, invoiceNo: "ab12345678"));
        Assert.Equal("AB12345678", goodInvoice.GetProperty("invoiceNo").GetString());

        var numberAmount = await _admin.PostAsJsonAsync(C("/quick-entries"), new { kind = "expense", date = "2026-12-05", categoryCode = "rent", paymentMethod = "bank", amount = 100 }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, numberAmount.StatusCode);

        var missing = await _admin.PostAsJsonAsync(C("/quick-entries"), new { }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        var beforeStart = await PostAsync(Card(date: "2025-12-31"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, beforeStart.StatusCode);
        Assert.Equal(1, await TrialUsedAsync());
    }

    [Fact]
    public async Task A_missing_account_is_explained()
    {
        await using (var book = await OpenBookAsync())
        {
            var rent = await book.Accounts.FirstAsync(a => a.Name == "租金支出");
            rent.IsActive = false;
            await book.SaveChangesAsync();
        }
        var setup = await (await _admin.GetAsync(C("/quick-entries/setup"))).ReadJsonAsync();
        var rentButton = setup.GetProperty("categories").EnumerateArray().First(c => c.GetProperty("code").GetString() == "rent");
        Assert.Equal(JsonValueKind.Null, rentButton.GetProperty("account").GetProperty("accountId").ValueKind);
        var card = setup.GetProperty("paymentMethods").EnumerateArray().First(m => m.GetProperty("method").GetString() == "credit_card");
        Assert.Equal("2142", card.GetProperty("paying").GetProperty("accountCode").GetString());
        Assert.Equal("1142", card.GetProperty("receiving").GetProperty("accountCode").GetString());

        var r = await PostAsync(Card());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        Assert.Equal("QUICK_ENTRY_ACCOUNT_MISSING", await CodeOf(r));
        Assert.Equal(0, await TrialUsedAsync());
    }

    [Fact]
    public async Task The_trial_limit_applies_to_cards()
    {
        await using (var book = await OpenBookAsync())
        {
            for (var i = 0; i < 20; i++)
            {
                book.Documents.Add(new Document
                {
                    Id = Guid.NewGuid(), DocNo = $"Q20261100{i:00}", DocDate = new DateOnly(2026, 11, 1), Status = Core.Accounting.EntryStatus.Pending,
                    Total = 1, Subtotal = 1, CountsTowardTrial = true, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
                });
            }
            await book.SaveChangesAsync();
        }
        var r = await PostAsync(Card());
        Assert.Equal(HttpStatusCode.PaymentRequired, r.StatusCode);
        Assert.Equal("TRIAL_LIMIT_REACHED", await CodeOf(r));
    }

    [Fact]
    public async Task Receipts_are_attached_inside_the_book()
    {
        var card = await CreateAsync();
        var id = card.GetProperty("id").GetGuid();
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };

        var upload = await UploadAsync(id, png, "image/png", "收據.png");
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        var a = await upload.ReadJsonAsync();
        Assert.Equal("收據.png", a.GetProperty("fileName").GetString());
        Assert.Equal(png.Length, a.GetProperty("size").GetInt64());

        var download = await _admin.GetAsync(C($"/quick-entries/{id}/attachments/{a.GetProperty("id").GetGuid()}"));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("image/png", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal(png, await download.Content.ReadAsByteArrayAsync());

        var listed = await (await _admin.GetAsync(C($"/quick-entries/{id}"))).ReadJsonAsync();
        Assert.Single(listed.GetProperty("attachments").EnumerateArray());

        var exe = await UploadAsync(id, [0x4D, 0x5A], "application/x-msdownload", "virus.exe");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, exe.StatusCode);
        Assert.Equal("FILE_TYPE_NOT_ALLOWED", await CodeOf(exe));
        var empty = await UploadAsync(id, [], "image/png", "empty.png");
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(0, await TrialUsedAsync() - 1); // attachments are not records
    }

    [Fact]
    public async Task Viewers_can_read_but_not_create()
    {
        await CreateAsync();
        var auditor = await UserAsync("auditor1", BuiltInRoles.AuditorId);
        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync(C("/quick-entries"))).StatusCode);
        var r = await auditor.PostAsJsonAsync(C("/quick-entries"), Card(), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        var list = await (await _admin.GetAsync(C("/quick-entries"))).ReadJsonAsync();
        Assert.Single(list.EnumerateArray());
    }

    private async Task<HttpResponseMessage> UploadAsync(Guid id, byte[] bytes, string mime, string name)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(mime);
        form.Add(file, "file", name);
        return await _admin.PostAsync(C($"/quick-entries/{id}/attachments"), form);
    }

    private async Task<CompanyDbContext> OpenBookAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var company = await db.Companies.AsNoTracking().FirstAsync(c => c.Id == Cid);
        return await _factory.Services.GetRequiredService<CompanyBooks>().OpenAsync(Cid, company.DbLocation);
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
