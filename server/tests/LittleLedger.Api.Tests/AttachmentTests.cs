using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleLedger.Api.Tests;

/// <summary>B10 附件: the same file uploaded twice is stored once; previews; the type comes from the bytes.</summary>
public class AttachmentTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private HttpClient _admin = null!;
    private Dictionary<string, Guid> _acct = null!;
    private Guid Cid => _factory.CompanyId;

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 9, 8, 7];
    private static readonly byte[] Pdf = "%PDF-1.7\n%test\n"u8.ToArray();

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

    private async Task<Guid> DraftAsync() => (await _admin.PostOkAsync(C("/journal-entries"), new
    {
        entryDate = "2026-12-01", entryType = "payment", memo = "房租",
        lines = new object[] { new { accountId = _acct["6252"], debit = "1000.00" }, new { accountId = _acct["1111"], credit = "1000.00" } },
    })).GetProperty("id").GetGuid();

    private async Task<HttpResponseMessage> UploadAsync(string url, byte[] bytes, string mime, string name)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(mime);
        form.Add(file, "file", name);
        return await _admin.PostAsync(url, form);
    }

    private async Task<(int Links, int Blobs)> CountAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var company = await db.Companies.AsNoTracking().FirstAsync(c => c.Id == Cid);
        await using var book = await _factory.Services.GetRequiredService<CompanyBooks>().OpenAsync(Cid, company.DbLocation);
        return (await book.Attachments.CountAsync(), await book.AttachmentBlobs.CountAsync());
    }

    [Fact]
    public async Task The_same_file_uploaded_twice_is_stored_once()
    {
        var a = await DraftAsync();
        var b = await DraftAsync();
        var first = await UploadAsync(C($"/journal-entries/{a}/attachments"), Png, "image/png", "收據.png");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstId = (await first.ReadJsonAsync()).GetProperty("id").GetGuid();

        // Again on the same entry: the existing attachment comes back, nothing new is linked.
        var again = await UploadAsync(C($"/journal-entries/{a}/attachments"), Png, "image/png", "收據 (1).png");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(firstId, (await again.ReadJsonAsync()).GetProperty("id").GetGuid());

        // On another entry: a second link to the same stored file.
        var other = await UploadAsync(C($"/journal-entries/{b}/attachments"), Png, "image/png", "影本.png");
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Equal((2, 1), await CountAsync());

        var otherId = (await other.ReadJsonAsync()).GetProperty("id").GetGuid();
        var download = await _admin.GetAsync(C($"/journal-entries/{b}/attachments/{otherId}"));
        Assert.Equal(Png, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        var preview = await _admin.GetAsync(C($"/journal-entries/{b}/attachments/{otherId}?inline=true"));
        Assert.Null(preview.Content.Headers.ContentDisposition);
        Assert.Equal("image/png", preview.Content.Headers.ContentType?.MediaType);

        var list = await (await _admin.GetAsync(C($"/journal-entries/{a}/attachments"))).ReadJsonAsync();
        Assert.Equal(["收據.png"], list.EnumerateArray().Select(x => x.GetProperty("fileName").GetString()));
    }

    [Fact]
    public async Task Deleting_a_draft_frees_files_no_one_else_uses()
    {
        var keep = await DraftAsync();
        var gone = await DraftAsync();
        await UploadAsync(C($"/journal-entries/{keep}/attachments"), Png, "image/png", "a.png");
        await UploadAsync(C($"/journal-entries/{gone}/attachments"), Png, "image/png", "a.png");
        await UploadAsync(C($"/journal-entries/{gone}/attachments"), Jpeg, "image/jpeg", "b.jpg");
        Assert.Equal((3, 2), await CountAsync());

        var entry = await (await _admin.GetAsync(C($"/journal-entries/{gone}"))).ReadJsonAsync();
        using var delete = new HttpRequestMessage(HttpMethod.Delete, C($"/journal-entries/{gone}"));
        delete.Headers.TryAddWithoutValidation("If-Match", entry.GetProperty("version").GetInt32().ToString());
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.SendAsync(delete)).StatusCode);
        Assert.Equal((1, 1), await CountAsync());
    }

    [Fact]
    public async Task The_type_comes_from_the_file_not_its_name()
    {
        var id = await DraftAsync();
        var renamed = await UploadAsync(C($"/journal-entries/{id}/attachments"), Pdf, "image/png", @"C:\Users\me\發票.png");
        var dto = await renamed.ReadJsonAsync();
        Assert.Equal("application/pdf", dto.GetProperty("mime").GetString());
        Assert.Equal("發票.png", dto.GetProperty("fileName").GetString());

        var exe = await UploadAsync(C($"/journal-entries/{id}/attachments"), [0x4D, 0x5A, 0, 0], "image/png", "photo.png");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, exe.StatusCode);
    }

    [Fact]
    public async Task Five_files_per_record_and_none_on_void_or_unknown_records()
    {
        var id = await DraftAsync();
        for (var i = 0; i < 5; i++)
        {
            var bytes = Png.Append((byte)i).ToArray();
            Assert.Equal(HttpStatusCode.Created, (await UploadAsync(C($"/journal-entries/{id}/attachments"), bytes, "image/png", $"{i}.png")).StatusCode);
        }
        var sixth = await UploadAsync(C($"/journal-entries/{id}/attachments"), Jpeg, "image/jpeg", "6.jpg");
        Assert.Equal(HttpStatusCode.Conflict, sixth.StatusCode);
        Assert.Equal("TOO_MANY_ATTACHMENTS", (await sixth.ReadJsonAsync()).GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(C($"/journal-entries/{Guid.NewGuid()}/attachments"), Png, "image/png", "x.png")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync(C($"/receipts/{Guid.NewGuid()}/attachments"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync(C($"/journal-entries/{id}/attachments/{Guid.NewGuid()}"))).StatusCode);
    }
}
