using System.Text;
using System.Text.Json;
using LittleLedger.Core.TaxParams;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace LittleLedger.Core.Tests;

public class TaxParamTests
{
    private static readonly DateOnly D2025 = new(2025, 1, 1);
    private static readonly DateOnly D2026 = new(2026, 1, 1);

    private static TaxParam P(string key, decimal value, DateOnly from, DateOnly? to = null) =>
        new(key, TaxParam.DecimalValue(value), from, to, "測試");

    // ---------- built-in parameters ----------

    [Fact]
    public void Minimum_wage_differs_between_2025_12_31_and_2026_01_01()
    {
        var all = BuiltInTaxParams.All;
        Assert.Equal(28590m, TaxParamTimeline.Find(all, TaxParamKeys.MinWageMonthly, new DateOnly(2025, 12, 31))!.AsDecimal());
        Assert.Equal(29500m, TaxParamTimeline.Find(all, TaxParamKeys.MinWageMonthly, new DateOnly(2026, 1, 1))!.AsDecimal());
        Assert.Equal(190m, TaxParamTimeline.Find(all, TaxParamKeys.MinWageHourly, new DateOnly(2025, 12, 31))!.AsDecimal());
        Assert.Equal(196m, TaxParamTimeline.Find(all, TaxParamKeys.MinWageHourly, new DateOnly(2026, 12, 31))!.AsDecimal());
        Assert.Equal(30900m, TaxParamTimeline.Find(all, TaxParamKeys.MinWageMonthly, new DateOnly(2027, 1, 1))!.AsDecimal());
    }

    [Fact]
    public void Built_in_parameters_cover_2026_without_overlaps()
    {
        TaxParamTimeline.Merge([], BuiltInTaxParams.All); // throws on overlap
        var day = new DateOnly(2026, 6, 30);
        Assert.Equal(0.05m, TaxParamTimeline.Find(BuiltInTaxParams.All, TaxParamKeys.VatRate, day)!.AsDecimal());
        Assert.Equal(0.0211m, TaxParamTimeline.Find(BuiltInTaxParams.All, TaxParamKeys.NhiSupplementRate, day)!.AsDecimal());
        foreach (var key in BuiltInTaxParams.All.Select(p => p.Key).Distinct())
        {
            Assert.True(TaxParamKeys.IsValidKey(key), key);
            Assert.NotNull(TaxParamTimeline.Find(BuiltInTaxParams.All, key, day));
        }
        Assert.Null(TaxParamTimeline.Find(BuiltInTaxParams.All, TaxParamKeys.VatRate, new DateOnly(2024, 12, 31)));
    }

    [Fact]
    public void Values_are_decimal_strings()
    {
        Assert.Equal("\"0.0517\"", TaxParam.DecimalValue(0.0517m));
        Assert.Throws<InvalidOperationException>(() => new TaxParam("x", "{\"a\":1}", D2026, null, "s").AsDecimal());
        Assert.Throws<InvalidOperationException>(() => new TaxParam("x", "0.05", D2026, null, "s").AsDecimal());
    }

    // ---------- timeline merge ----------

    [Fact]
    public void New_period_closes_the_open_ended_one()
    {
        var changes = TaxParamTimeline.Merge([P("vat_rate", 0.05m, D2025)], [P("vat_rate", 0.06m, D2026)]);

        Assert.Equal(2, changes.Count);
        var closed = changes.Single(c => c.Change == TaxParamChange.Closed);
        Assert.Equal(new DateOnly(2025, 12, 31), closed.Param.EffectiveTo);
        Assert.Equal(D2025, closed.Before!.EffectiveFrom);
        Assert.Equal(TaxParamChange.Added, changes.Single(c => c.Param.EffectiveFrom == D2026).Change);
    }

    [Fact]
    public void Identical_rows_are_unchanged_and_different_values_are_corrections()
    {
        Assert.Empty(TaxParamTimeline.Merge([P("vat_rate", 0.05m, D2025)], [P("vat_rate", 0.05m, D2025)]));

        var fix = TaxParamTimeline.Merge([P("nhi_rate", 0.0517m, D2025)], [P("nhi_rate", 0.0520m, D2025)]);
        Assert.Equal(TaxParamChange.Updated, Assert.Single(fix).Change);
        Assert.Equal(0.0517m, fix[0].Before!.AsDecimal());
    }

    [Fact]
    public void Added_rows_that_are_followed_by_a_later_one_get_closed_too()
    {
        var changes = TaxParamTimeline.Merge([], [P("w", 1m, D2025), P("w", 2m, D2026)]);
        Assert.Equal(new DateOnly(2025, 12, 31), changes.Single(c => c.Param.EffectiveFrom == D2025).Param.EffectiveTo);
        Assert.All(changes, c => Assert.Equal(TaxParamChange.Added, c.Change));
    }

    [Fact]
    public void Overlaps_and_bad_ranges_are_refused()
    {
        Assert.Throws<TaxParamConflictException>(() =>
            TaxParamTimeline.Merge([P("w", 1m, D2025, new DateOnly(2026, 3, 31))], [P("w", 2m, D2026)]));
        Assert.Throws<TaxParamConflictException>(() => TaxParamTimeline.Merge([], [P("w", 1m, D2026), P("w", 2m, D2026)]));
        Assert.Throws<TaxParamConflictException>(() => TaxParamTimeline.Merge([], [P("w", 1m, D2026, D2025)]));
    }

    // ---------- signed packages ----------

    private static (string KeyId, byte[] Public, Ed25519PrivateKeyParameters Private) NewKey()
    {
        var gen = new Ed25519KeyPairGenerator();
        gen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var pair = gen.GenerateKeyPair();
        return ("test-key", ((Ed25519PublicKeyParameters)pair.Public).GetEncoded(), (Ed25519PrivateKeyParameters)pair.Private);
    }

    internal static byte[] Sign(Ed25519PrivateKeyParameters key, string keyId, string payloadJson)
    {
        var payload = Encoding.UTF8.GetBytes(payloadJson);
        var signer = new Ed25519Signer();
        signer.Init(true, key);
        signer.BlockUpdate(payload, 0, payload.Length);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            keyId,
            payload = Convert.ToBase64String(payload),
            signature = Convert.ToBase64String(signer.GenerateSignature()),
        });
    }

    private const string Payload = """
        {"packageId":"tw-2027.1","issuedAt":"2026-12-20T00:00:00+08:00","description":"116 年參數",
         "params":[{"key":"nhi_rate","value":"0.0520","effectiveFrom":"2027-01-01","source":"健保署公告"},
                   {"key":"brackets","value":[{"upTo":"10000","rate":"0.05"}],"effectiveFrom":"2027-01-01","effectiveTo":"2027-12-31","source":"x"}]}
        """;

    [Fact]
    public void Opens_a_package_signed_with_a_trusted_key()
    {
        var (id, pub, priv) = NewKey();
        var package = TaxParamPackage.Open(Sign(priv, id, Payload), new Dictionary<string, byte[]> { [id] = pub });

        Assert.Equal("tw-2027.1", package.PackageId);
        Assert.Equal(2, package.Params.Count);
        Assert.Equal(0.0520m, package.Params[0].AsDecimal());
        Assert.Null(package.Params[0].EffectiveTo);
        Assert.StartsWith("[", package.Params[1].Value);
    }

    [Fact]
    public void Refuses_untrusted_tampered_or_malformed_packages()
    {
        var (id, pub, priv) = NewKey();
        var (_, otherPub, _) = NewKey();
        var trusted = new Dictionary<string, byte[]> { [id] = pub };
        var file = Sign(priv, id, Payload);

        string Code(byte[] f, IReadOnlyDictionary<string, byte[]> keys) =>
            Assert.Throws<TaxParamPackageException>(() => TaxParamPackage.Open(f, keys)).Code;

        Assert.Equal("TAX_PACKAGE_UNTRUSTED", Code(file, new Dictionary<string, byte[]>()));
        Assert.Equal("TAX_PACKAGE_SIGNATURE_INVALID", Code(file, new Dictionary<string, byte[]> { [id] = otherPub }));

        var envelope = JsonSerializer.Deserialize<Dictionary<string, string>>(file)!;
        envelope["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Payload.Replace("0.0520", "0.0001")));
        Assert.Equal("TAX_PACKAGE_SIGNATURE_INVALID", Code(JsonSerializer.SerializeToUtf8Bytes(envelope), trusted));

        Assert.Equal("TAX_PACKAGE_INVALID", Code("not json"u8.ToArray(), trusted));
        Assert.Equal("TAX_PACKAGE_INVALID", Code(Sign(priv, id, "{\"packageId\":\"x\"}"), trusted));
        Assert.Equal("TAX_PACKAGE_INVALID", Code(Sign(priv, id, Payload.Replace("\"0.0520\"", "0.0520")), trusted)); // JSON number
        Assert.Equal("TAX_PACKAGE_INVALID", Code(Sign(priv, id, Payload.Replace("2027-01-01\",\"source\":\"健保署公告\"", "2027/01/01\",\"source\":\"健保署公告\"")), trusted));
        Assert.Empty(TaxParamSigningKeys.Production);
    }
}

/// <summary>A package produced by tools/tax-params/sign.mjs (throwaway test key) must verify in .NET.</summary>
public class TaxParamSignerInteropTests
{
    private const string PublicKey = "NC7BgDbn2K7KrLU8j4wxI4dpgMMlK3aCIYdbyh7/pSE=";

    private const string File = """
        {
          "keyId": "interop",
          "payload": "eyJwYWNrYWdlSWQiOiJpbnRlcm9wLTEiLCJpc3N1ZWRBdCI6IjIwMjYtMTItMDVUMDA6MDA6MDArMDg6MDAiLCJkZXNjcmlwdGlvbiI6ImludGVyb3AgdGVzdCIsInBhcmFtcyI6W3sia2V5IjoidmF0X3JhdGUiLCJ2YWx1ZSI6IjAuMDUiLCJlZmZlY3RpdmVGcm9tIjoiMjAyNS0wMS0wMSIsInNvdXJjZSI6IuiyoeaUv+mDqCJ9XX0K",
          "signature": "Dpd9+koXgorJsmRewDAk06QkqreWAZ+LPVyyGzO27SIN8BZY4L/F1+BGHZbFYitBD3ufkHMYm74nObWp5SYvAQ=="
        }
        """;

    [Fact]
    public void Node_signed_package_verifies()
    {
        var package = TaxParamPackage.Open(System.Text.Encoding.UTF8.GetBytes(File),
            new Dictionary<string, byte[]> { ["interop"] = Convert.FromBase64String(PublicKey) });
        Assert.Equal("interop-1", package.PackageId);
        Assert.Equal("財政部", Assert.Single(package.Params).Source);
        Assert.Equal(0.05m, package.Params[0].AsDecimal());
    }
}
