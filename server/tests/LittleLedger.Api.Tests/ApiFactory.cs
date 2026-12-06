using System.Net.Http.Json;
using System.Text.Json;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Core.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace LittleLedger.Api.Tests;

/// <summary>Hosts the API against a fresh data directory (its own system.db) per instance.</summary>
public class ApiFactory : WebApplicationFactory<Program>
{
    public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "ll-tests-" + Guid.NewGuid().ToString("N"));

    public Edition Edition { get; set; } = Edition.Trial;

    /// <summary>Use the real licence file instead of <see cref="Edition"/> (T2 tests).</summary>
    public bool RealLicensing { get; init; }

    /// <summary>Controllable clock (lockout expiry, token lifetimes, TOTP steps).</summary>
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 5, 1, 0, 0, TimeSpan.Zero));

    public const string AdminUsername = "admin";
    public const string AdminPassword = "admin-pass-123";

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
        builder.UseSetting("Storage:KeyStore", "file");
        builder.UseSetting("Backup:SchedulerEnabled", "false");
        builder.ConfigureServices(services =>
        {
            if (!RealLicensing)
            {
                services.RemoveAll<IEditionProvider>();
                services.AddSingleton<IEditionProvider>(new FixedEditionProvider(() => Edition));
            }
            services.RemoveAll<LittleLedger.Api.Features.Licensing.ILicenseTrust>();
            services.AddSingleton<LittleLedger.Api.Features.Licensing.ILicenseTrust>(new TestLicenseTrust());
            services.RemoveAll<LittleLedger.Api.Features.TaxParams.ITaxParamTrust>();
            services.AddSingleton<LittleLedger.Api.Features.TaxParams.ITaxParamTrust>(new TestTaxParamTrust());
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    /// <summary>Company created by <see cref="CreateAdminClientAsync"/> (wizard step 3).</summary>
    public Guid CompanyId { get; private set; }

    /// <summary>
    /// Runs setup step 2 (first administrator) and, unless told otherwise, step 3 (the company,
    /// whose administrator the setup admin becomes). Returns a client signed in as that admin.
    /// </summary>
    public async Task<HttpClient> CreateAdminClientAsync(bool withCompany = true)
    {
        var client = CreateClient();
        var signedIn = await client.PostOkAsync("/api/v1/setup/admin", new
        {
            username = AdminUsername,
            displayName = "系統管理員",
            password = AdminPassword,
        });
        client.DefaultRequestHeaders.Authorization = new("Bearer", signedIn.GetProperty("accessToken").GetString());
        if (withCompany)
            CompanyId = (await client.PostOkAsync("/api/v1/companies", TestData.Company())).GetProperty("id").GetGuid();
        return client;
    }

    /// <summary>Client carrying the given access token.</summary>
    public HttpClient CreateClient(string accessToken)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", accessToken);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(DataDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Test signing key for tax-parameter packages (production keys are compiled in).</summary>
    public static readonly Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters PackageKey =
        new(new Org.BouncyCastle.Security.SecureRandom());

    public const string PackageKeyId = "test-2026";

    /// <summary>Signs a package payload the way tools/tax-params/sign.mjs does.</summary>
    public static byte[] SignPackage(string payloadJson, Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters? key = null)
    {
        var payload = System.Text.Encoding.UTF8.GetBytes(payloadJson);
        var signer = new Org.BouncyCastle.Crypto.Signers.Ed25519Signer();
        signer.Init(true, key ?? PackageKey);
        signer.BlockUpdate(payload, 0, payload.Length);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            keyId = PackageKeyId,
            payload = Convert.ToBase64String(payload),
            signature = Convert.ToBase64String(signer.GenerateSignature()),
        });
    }

    public const string LicenseKeyId = "test-license";

    /// <summary>Signs a licence payload the way tools/license/license.mjs does (same envelope as packages).</summary>
    public static byte[] SignLicense(object payload, Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters? key = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        var signer = new Org.BouncyCastle.Crypto.Signers.Ed25519Signer();
        signer.Init(true, key ?? PackageKey);
        signer.BlockUpdate(bytes, 0, bytes.Length);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            keyId = LicenseKeyId,
            payload = Convert.ToBase64String(bytes),
            signature = Convert.ToBase64String(signer.GenerateSignature()),
        });
    }

    private sealed class TestLicenseTrust : LittleLedger.Api.Features.Licensing.ILicenseTrust
    {
        public IReadOnlyDictionary<string, byte[]> Keys { get; } =
            new Dictionary<string, byte[]> { [LicenseKeyId] = PackageKey.GeneratePublicKey().GetEncoded() };
    }

    private sealed class TestTaxParamTrust : LittleLedger.Api.Features.TaxParams.ITaxParamTrust
    {
        public IReadOnlyDictionary<string, byte[]> Keys { get; } =
            new Dictionary<string, byte[]> { [PackageKeyId] = PackageKey.GeneratePublicKey().GetEncoded() };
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
