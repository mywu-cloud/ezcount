using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LittleLedger.Api.Features.Backups;
using LittleLedger.Data;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleLedger.Api.Tests;

public class BackupTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;
    private Guid Cid => _factory.CompanyId;

    public async Task InitializeAsync()
    {
        _admin = await _factory.CreateAdminClientAsync();
        await _admin.PostOkAsync($"/api/v1/companies/{Cid}/accounts/import-template", new { template = "company" });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private string C(string suffix) => $"/api/v1/companies/{Cid}{suffix}";

    private async Task SetPasswordAsync(string password = "backup-pass-1") =>
        Assert.Equal(HttpStatusCode.OK, (await _admin.PutAsJsonAsync(C("/backup-settings"), new { password }, ApiFactory.Json)).StatusCode);

    private async Task<Guid> BackupAsync() =>
        (await _admin.PostOkAsync(C("/backups"), new { })).GetProperty("id").GetGuid();

    private async Task<List<JsonElement>> AccountsAsync(Guid company, string query = "?includeInactive=true") =>
        (await (await _admin.GetAsync($"/api/v1/companies/{company}/accounts{query}")).ReadJsonAsync()).EnumerateArray().ToList();

    private static JsonElement ByCode(List<JsonElement> list, string code) => list.Single(a => a.GetProperty("code").GetString() == code);

    private async Task<Guid> AddAccountAsync(string code, string name)
    {
        var header = ByCode(await AccountsAsync(Cid), "111").GetProperty("id").GetGuid();
        return (await _admin.PostOkAsync(C("/accounts"), new { code, name, parentId = header })).GetProperty("id").GetGuid();
    }

    private async Task<CompanyDbContext> OpenBookAsync(Guid cid)
    {
        using var scope = _factory.Services.CreateScope();
        var location = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Companies.Where(c => c.Id == cid).Select(c => c.DbLocation).SingleAsync();
        return await _factory.Services.GetRequiredService<CompanyBooks>().OpenAsync(cid, location);
    }

    private static async Task<string?> CodeOf(HttpResponseMessage r) => (await r.ReadJsonAsync()).GetProperty("code").GetString();

    // ---------- the A9 acceptance scenario ----------

    [Fact]
    public async Task Restore_to_sandbox_shows_backed_up_data_and_leaves_the_real_book_alone()
    {
        await SetPasswordAsync();
        var fx = await AddAccountAsync("1114", "外幣存款");
        var backupId = await BackupAsync();

        // After the backup: one account is removed outright, another is deactivated.
        await using (var book = await OpenBookAsync(Cid))
            await book.Accounts.Where(a => a.Id == fx).ExecuteDeleteAsync();
        var petty = ByCode(await AccountsAsync(Cid), "1112");
        using var off = new HttpRequestMessage(HttpMethod.Put, C($"/accounts/{petty.GetProperty("id").GetGuid()}"))
        {
            Content = JsonContent.Create(new { code = "1112", name = "零用金", isActive = false }, options: ApiFactory.Json),
        };
        off.Headers.TryAddWithoutValidation("If-Match", "1");
        Assert.Equal(HttpStatusCode.OK, (await _admin.SendAsync(off)).StatusCode);

        var response = await _admin.PostAsJsonAsync(C($"/backups/{backupId}/restore-sandbox"), new { }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var sandboxId = (await response.ReadJsonAsync()).GetProperty("sandboxCompanyId").GetGuid();

        // Sandbox: the backup's state.
        var sandbox = await AccountsAsync(sandboxId);
        Assert.Equal("外幣存款", ByCode(sandbox, "1114").GetProperty("name").GetString());
        Assert.True(ByCode(sandbox, "1112").GetProperty("isActive").GetBoolean());

        // Real book: unchanged by the restore.
        var real = await AccountsAsync(Cid);
        Assert.DoesNotContain(real, a => a.GetProperty("code").GetString() == "1114");
        Assert.False(ByCode(real, "1112").GetProperty("isActive").GetBoolean());

        var companies = (await (await _admin.GetAsync("/api/v1/companies")).ReadJsonAsync()).EnumerateArray().ToList();
        var listed = companies.Single(c => c.GetProperty("id").GetGuid() == sandboxId);
        Assert.Equal(Cid, listed.GetProperty("sandboxOf").GetGuid());
        Assert.Contains("沙盒", listed.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Sandbox_is_read_only_and_does_not_use_up_the_trial_company()
    {
        await SetPasswordAsync();
        var sandboxId = (await (await _admin.PostAsJsonAsync(C($"/backups/{await BackupAsync()}/restore-sandbox"), new { }, ApiFactory.Json))
            .ReadJsonAsync()).GetProperty("sandboxCompanyId").GetGuid();
        var header = ByCode(await AccountsAsync(sandboxId), "111").GetProperty("id").GetGuid();

        var write = await _admin.PostAsJsonAsync($"/api/v1/companies/{sandboxId}/accounts", new { code = "1119", name = "X", parentId = header }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, write.StatusCode);
        Assert.Equal("SANDBOX_READONLY", await CodeOf(write));
        Assert.Equal("SANDBOX_READONLY", await CodeOf(await _admin.PostAsJsonAsync($"/api/v1/companies/{sandboxId}/backups", new { }, ApiFactory.Json)));
        using var edit = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/companies/{sandboxId}")
        {
            Content = JsonContent.Create(TestData.Company("改沙盒"), options: ApiFactory.Json),
        };
        edit.Headers.TryAddWithoutValidation("If-Match", "1");
        Assert.Equal("SANDBOX_READONLY", await CodeOf(await _admin.SendAsync(edit)));

        // Trial: the sandbox is not a second company, and a real second company is still refused.
        var second = await _admin.PostAsJsonAsync("/api/v1/companies", TestData.Company("第二家", "04595257"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.PaymentRequired, second.StatusCode);
        Assert.Equal(1, (await second.ReadJsonAsync()).GetProperty("used").GetInt32());
    }

    [Fact]
    public async Task A_new_sandbox_replaces_the_previous_one()
    {
        await SetPasswordAsync();
        var backupId = await BackupAsync();
        var first = (await (await _admin.PostAsJsonAsync(C($"/backups/{backupId}/restore-sandbox"), new { }, ApiFactory.Json)).ReadJsonAsync())
            .GetProperty("sandboxCompanyId").GetGuid();
        var second = (await (await _admin.PostAsJsonAsync(C($"/backups/{backupId}/restore-sandbox"), new { }, ApiFactory.Json)).ReadJsonAsync())
            .GetProperty("sandboxCompanyId").GetGuid();

        Assert.NotEqual(first, second);
        var ids = (await (await _admin.GetAsync("/api/v1/companies")).ReadJsonAsync()).EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToList();
        Assert.DoesNotContain(first, ids);
        Assert.Contains(second, ids);
        Assert.False(File.Exists(_factory.Services.GetRequiredService<StorageOptions>().CompanyBookPath(first)));
    }

    // ---------- restore over the real book ----------

    [Fact]
    public async Task Restore_replaces_the_book_after_taking_a_safety_backup_that_can_undo_it()
    {
        await SetPasswordAsync();
        var backupId = await BackupAsync();
        await AddAccountAsync("1114", "外幣存款");

        var unconfirmed = await _admin.PostAsJsonAsync(C($"/backups/{backupId}/restore"), new { }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);

        var restored = await _admin.PostOkAsync(C($"/backups/{backupId}/restore"), new { confirm = true });
        Assert.DoesNotContain(await AccountsAsync(Cid), a => a.GetProperty("code").GetString() == "1114");

        var safetyId = restored.GetProperty("preRestoreBackupId").GetGuid();
        var list = (await (await _admin.GetAsync(C("/backups"))).ReadJsonAsync()).EnumerateArray().ToList();
        Assert.Equal("pre_restore", list.Single(b => b.GetProperty("id").GetGuid() == safetyId).GetProperty("kind").GetString());

        await _admin.PostOkAsync(C($"/backups/{safetyId}/restore"), new { confirm = true });
        Assert.Contains(await AccountsAsync(Cid), a => a.GetProperty("code").GetString() == "1114");

        // The restored book is still encrypted with the company's key and still writable.
        await AddAccountAsync("1115", "定期存款");
    }

    // ---------- encryption and integrity ----------

    [Fact]
    public async Task Book_and_backup_files_are_encrypted()
    {
        await SetPasswordAsync();
        await AddAccountAsync("1114", "外幣存款");
        await BackupAsync();

        var storage = _factory.Services.GetRequiredService<StorageOptions>();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var book = File.ReadAllBytes(storage.CompanyBookPath(Cid));
        Assert.False(BookFiles.IsPlaintext(storage.CompanyBookPath(Cid)));
        Assert.Equal(-1, book.AsSpan().IndexOf(Encoding.UTF8.GetBytes("外幣存款")));

        var archive = Directory.GetFiles(storage.BackupDirectory(Cid), "*.llbak").Single();
        var bytes = File.ReadAllBytes(archive);
        Assert.Equal(-1, bytes.AsSpan().IndexOf("SQLite format 3"u8));
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes("外幣存款")));
        Assert.Empty(Directory.Exists(storage.TempDirectory) ? Directory.GetFileSystemEntries(storage.TempDirectory) : []);
    }

    [Fact]
    public async Task Tampered_backup_is_refused()
    {
        await SetPasswordAsync();
        var backupId = await BackupAsync();
        var storage = _factory.Services.GetRequiredService<StorageOptions>();
        var archive = Directory.GetFiles(storage.BackupDirectory(Cid), "*.llbak").Single();
        var bytes = File.ReadAllBytes(archive);
        bytes[^50] ^= 0xFF;
        File.WriteAllBytes(archive, bytes);

        var response = await _admin.PostAsJsonAsync(C($"/backups/{backupId}/restore-sandbox"), new { }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("BACKUP_CORRUPT", await CodeOf(response));

        File.Delete(archive);
        Assert.Equal("BACKUP_FILE_MISSING", await CodeOf(await _admin.PostAsJsonAsync(C($"/backups/{backupId}/restore-sandbox"), new { }, ApiFactory.Json)));
    }

    [Fact]
    public async Task Plaintext_book_from_an_earlier_version_is_encrypted_on_open()
    {
        var storage = _factory.Services.GetRequiredService<StorageOptions>();
        var path = storage.CompanyBookPath(Cid);
        var books = _factory.Services.GetRequiredService<CompanyBooks>();
        // Turn the book back into a plaintext file without a key, as A8 created it.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        BookFiles.Export(path, books.GetKey(Cid), path + ".plain", null);
        BookFiles.Replace(path + ".plain", path);
        _factory.Services.GetRequiredService<Data.Security.IKeyStore>().Delete(CompanyBooks.KeyName(Cid));
        books.Invalidate(path);
        Assert.True(BookFiles.IsPlaintext(path));

        Assert.NotEmpty(await AccountsAsync(Cid));

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Assert.False(BookFiles.IsPlaintext(path));
    }

    [Fact]
    public async Task Missing_book_key_gives_a_clear_error()
    {
        var path = _factory.Services.GetRequiredService<StorageOptions>().CompanyBookPath(Cid);
        _factory.Services.GetRequiredService<Data.Security.IKeyStore>().Delete(CompanyBooks.KeyName(Cid));
        _factory.Services.GetRequiredService<CompanyBooks>().Invalidate(path);

        var response = await _admin.GetAsync(C("/accounts"));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("BOOK_KEY_MISSING", await CodeOf(response));
    }

    // ---------- password and settings ----------

    [Fact]
    public async Task Backups_need_a_backup_password()
    {
        var response = await _admin.PostAsJsonAsync(C("/backups"), new { }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("BACKUP_PASSWORD_NOT_SET", await CodeOf(response));

        var weak = await _admin.PutAsJsonAsync(C("/backup-settings"), new { password = "short" }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.Contains("備份密碼", (await weak.ReadJsonAsync()).GetProperty("errors").GetProperty("password")[0].GetString());

        await SetPasswordAsync();
        var settings = await (await _admin.GetAsync(C("/backup-settings"))).ReadJsonAsync();
        Assert.True(settings.GetProperty("passwordSet").GetBoolean());
        Assert.True(settings.GetProperty("scheduleEnabled").GetBoolean());
    }

    [Fact]
    public async Task Backups_made_before_a_password_change_stay_restorable()
    {
        await SetPasswordAsync("first-pass-1");
        var old = await BackupAsync();
        await SetPasswordAsync("second-pass-2");
        await BackupAsync();

        var response = await _admin.PostAsJsonAsync(C($"/backups/{old}/restore-sandbox"), new { }, ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // ---------- schedule and retention ----------

    private Task<int> RunSchedulerAsync() =>
        ScheduledBackupService.RunDueAsync(_factory.Services.GetRequiredService<IServiceScopeFactory>(), _factory.Clock, NullLogger.Instance, default);

    [Fact]
    public async Task Daily_schedule_keeps_thirty_days_plus_one_per_month()
    {
        Assert.Equal(0, await RunSchedulerAsync()); // no password yet
        await SetPasswordAsync();
        Assert.Equal(1, await RunSchedulerAsync());
        Assert.Equal(0, await RunSchedulerAsync()); // already done today

        // 12-05 → 12-31 → 2027-02-10: by then 12-05 is past 30 days and not December's last
        // backup, 12-31 is past 30 days but is December's keeper, 02-10 is recent.
        _factory.Clock.Advance(TimeSpan.FromDays(26));
        Assert.Equal(1, await RunSchedulerAsync());
        _factory.Clock.Advance(TimeSpan.FromDays(41));
        Assert.Equal(1, await RunSchedulerAsync());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var records = await db.Backups.Where(b => b.CompanyId == Cid).OrderBy(b => b.CreatedAt).ToListAsync();
        Assert.Equal(["2026-12-31", "2027-02-10"], records.Select(r => r.FileName[..8]).Select(d => $"{d[..4]}-{d[4..6]}-{d[6..]}"));
        Assert.Equal(records.Count, Directory.GetFiles(_factory.Services.GetRequiredService<StorageOptions>().BackupDirectory(Cid)).Length);
        Assert.Contains(db.AuditLog, a => a.Action == "delete" && a.Entity == "backup");
    }

    [Fact]
    public async Task Schedule_can_be_turned_off()
    {
        await SetPasswordAsync();
        await _admin.PutAsJsonAsync(C("/backup-settings"), new { scheduleEnabled = false }, ApiFactory.Json);
        Assert.Equal(0, await RunSchedulerAsync());
    }

    [Fact]
    public async Task Backup_and_restore_are_audited()
    {
        await SetPasswordAsync();
        var id = await BackupAsync();
        await _admin.PostAsJsonAsync(C($"/backups/{id}/restore-sandbox"), new { }, ApiFactory.Json);
        await _admin.PostOkAsync(C($"/backups/{id}/restore"), new { confirm = true });

        using var scope = _factory.Services.CreateScope();
        var actions = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().AuditLog
            .Where(a => a.CompanyId == Cid).Select(a => a.Action + " " + a.Entity).ToListAsync();
        Assert.Contains("update backup_settings", actions);
        Assert.Contains("backup backup", actions);
        Assert.Contains("restore_sandbox backup", actions);
        Assert.Contains("restore backup", actions);
        Assert.DoesNotContain(await scope.ServiceProvider.GetRequiredService<SystemDbContext>().AuditLog.Select(a => a.After ?? "").ToListAsync(),
            a => a.Contains("backup-pass-1"));
    }

    [Fact]
    public async Task A_backup_file_can_be_downloaded_still_encrypted_and_the_export_is_audited()
    {
        await SetPasswordAsync();
        var id = await BackupAsync();
        var res = await _admin.GetAsync(C($"/backups/{id}/file"));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 100);
        Assert.DoesNotContain("SQLite format", System.Text.Encoding.ASCII.GetString(bytes)); // never the plain book
        Assert.EndsWith(".llbak", res.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == "export" && a.Entity == "backup" && a.EntityId == id.ToString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await _admin.GetAsync($"/api/v1/companies/{Guid.NewGuid()}/backups/{id}/file")).StatusCode);
    }

    private static MultipartFormDataContent Upload(byte[] file, string? password)
    {
        var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(file), "file", "copy.llbak");
        if (password is not null) form.Add(new StringContent(password), "password");
        return form;
    }

    private async Task<byte[]> DownloadAsync(Guid id) => await (await _admin.GetAsync(C($"/backups/{id}/file"))).Content.ReadAsByteArrayAsync();

    [Fact]
    public async Task A_downloaded_file_can_be_imported_and_restored_to_a_sandbox()
    {
        await SetPasswordAsync();
        var file = await DownloadAsync(await BackupAsync());

        var wrong = await _admin.PostAsync(C("/backups/import"), Upload(file, "not-the-password"));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("備份密碼不正確", (await wrong.ReadJsonAsync()).GetProperty("errors").GetProperty("password")[0].GetString());

        var junk = await _admin.PostAsync(C("/backups/import"), Upload(Encoding.UTF8.GetBytes("hello, not a backup"), "backup-pass-1"));
        Assert.Equal("BACKUP_INVALID", (await junk.ReadJsonAsync()).GetProperty("code").GetString());

        var res = await _admin.PostAsync(C("/backups/import"), Upload(file, "backup-pass-1"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var body = await res.ReadJsonAsync();
        Assert.Equal("imported", body.GetProperty("backup").GetProperty("kind").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("sourceCompany").GetString()));
        var importedId = body.GetProperty("backup").GetProperty("id").GetGuid();

        var sandbox = (await _admin.PostOkAsync(C($"/backups/{importedId}/restore-sandbox"), new { })).GetProperty("sandboxCompanyId").GetGuid();
        Assert.NotEmpty(await AccountsAsync(sandbox));
    }

    [Fact]
    public async Task A_new_computer_gets_the_company_back_from_a_backup_file()
    {
        await SetPasswordAsync();
        await AddAccountAsync("1119", "零用金二");
        var file = await DownloadAsync(await BackupAsync());
        var company = await (await _admin.GetAsync($"/api/v1/companies/{Cid}")).ReadJsonAsync();

        using var other = new ApiFactory();
        var admin = await other.CreateAdminClientAsync(withCompany: false);
        var res = await admin.PostAsync("/api/v1/companies/import", Upload(file, "backup-pass-1"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var created = await res.ReadJsonAsync();
        var newId = created.GetProperty("id").GetGuid();
        Assert.NotEqual(Cid, newId);
        Assert.Equal(company.GetProperty("name").GetString(), created.GetProperty("name").GetString());
        Assert.Equal(company.GetProperty("taxId").GetString(), created.GetProperty("taxId").GetString());

        var accounts = (await (await admin.GetAsync($"/api/v1/companies/{newId}/accounts?includeInactive=true")).ReadJsonAsync()).EnumerateArray().ToList();
        Assert.Contains(accounts, a => a.GetProperty("name").GetString() == "零用金二");

        // The backup password carried over, and the file is listed as imported.
        var settings = await (await admin.GetAsync($"/api/v1/companies/{newId}/backup-settings")).ReadJsonAsync();
        Assert.True(settings.GetProperty("passwordSet").GetBoolean());
        var list = (await (await admin.GetAsync($"/api/v1/companies/{newId}/backups")).ReadJsonAsync()).EnumerateArray().ToList();
        Assert.Equal("imported", Assert.Single(list).GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync($"/api/v1/companies/{newId}/backups", JsonContent.Create(new { }))).StatusCode);

        // Trial: one company only.
        var again = await admin.PostAsync("/api/v1/companies/import", Upload(file, "backup-pass-1"));
        Assert.Equal(HttpStatusCode.PaymentRequired, again.StatusCode);
    }

    [Fact]
    public async Task Restored_books_do_not_keep_the_company_profile_table()
    {
        await SetPasswordAsync();
        var id = await BackupAsync();
        await _admin.PostOkAsync(C($"/backups/{id}/restore"), new { confirm = true });
        await using var book = await OpenBookAsync(Cid);
        var tables = await book.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'table'").ToListAsync();
        Assert.DoesNotContain("llbak_company", tables);
    }
}
