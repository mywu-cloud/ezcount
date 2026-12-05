using System.Net.Http.Json;
using System.Text.Json;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Core.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LittleLedger.Api.Tests;

/// <summary>Hosts the API against a fresh data directory (its own system.db) per instance.</summary>
public class ApiFactory : WebApplicationFactory<Program>
{
    public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "ll-tests-" + Guid.NewGuid().ToString("N"));

    public Edition Edition { get; set; } = Edition.Trial;

    public static readonly JsonSerializerOptions Json = CreateJson();

    private static JsonSerializerOptions CreateJson()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        JsonSetup.Configure(o);
        return o;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Storage:DataDirectory", DataDirectory);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IEditionProvider>();
            services.AddSingleton<IEditionProvider>(new FixedEditionProvider(() => Edition));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(DataDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class FixedEditionProvider(Func<Edition> edition) : IEditionProvider
    {
        public Task<Edition> GetCurrentEditionAsync(CancellationToken ct = default) => Task.FromResult(edition());
    }
}

public static class TestData
{
    public static object Company(string name = "小帳房測試有限公司", string? taxId = "22099131") => new
    {
        name,
        shortName = "小帳房",
        taxId,
        orgType = "company",
        vatType = "general_401",
        ownerName = "王小明",
        fiscalStartMonth = 1,
        startPeriod = "2026-01",
    };

    public static object User(string username, string password = "correct-horse-1") => new
    {
        username,
        displayName = "測試 " + username,
        email = $"{username}@example.com",
        password,
    };

    public static async Task<JsonElement> ReadJsonAsync(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(ApiFactory.Json));

    public static async Task<JsonElement> PostOkAsync(this HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body, ApiFactory.Json);
        Assert.True(response.IsSuccessStatusCode, $"{url} → {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.ReadJsonAsync();
    }
}
