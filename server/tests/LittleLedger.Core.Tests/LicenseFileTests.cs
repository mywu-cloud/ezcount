using System.Text;
using System.Text.Json;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Licensing;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace LittleLedger.Core.Tests;

public class LicenseFileTests
{
    // Made once with tools/license/license.mjs (Node's Ed25519); the private key was thrown away.
    private const string NodeKeyId = "dev-2026-12-06";
    private const string NodePublicKey = "IY5TEWo1Leb5Qllny9dFJCeQR9N1KHSM8YBMYy81Zdg=";
    private const string NodeFile = """{"keyId":"dev-2026-12-06","payload":"eyJsaWNlbnNlSWQiOiJMTC1ERVYtMTc5NjU2ODU0Mzg4MiIsImVkaXRpb24iOiJidXNpbmVzcyIsImxpY2Vuc2VlIjoi5ris6Kmm5ZWG6KGMIiwidGF4SWQiOm51bGwsInNlYXRzIjozLCJib29rcyI6MSwiaXNzdWVkQXQiOiIyMDI2LTEyLTA2VDE0OjQ5OjAzLjg4MloiLCJleHBpcmVzQXQiOm51bGwsInVwZGF0ZXNVbnRpbCI6bnVsbH0=","signature":"lJjUzpEfFlXpqEUfjxFkX4CQu751JFl6ZkNI9ogsJSfzXwjLw/eUSyU2Nkk/oICOnWV7cikiz7QpbF3m+riGAg=="}""";

    private static readonly Ed25519PrivateKeyParameters Key = new(new SecureRandom());
    private static readonly Dictionary<string, byte[]> Trusted = new() { ["k1"] = Key.GeneratePublicKey().GetEncoded() };

    private static byte[] Sign(object payload, string keyId = "k1", Ed25519PrivateKeyParameters? key = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        var signer = new Ed25519Signer();
        signer.Init(true, key ?? Key);
        signer.BlockUpdate(bytes, 0, bytes.Length);
        return JsonSerializer.SerializeToUtf8Bytes(new { keyId, payload = Convert.ToBase64String(bytes), signature = Convert.ToBase64String(signer.GenerateSignature()) });
    }

    private static object Payload(string edition = "pro", object? seats = null, string? expiresAt = "2027-12-31", string? updatesUntil = "2027-12-31") => new
    {
        licenseId = "LL-1", edition, licensee = "大成商行", taxId = "04595257", seats = seats ?? 3, books = 2,
        issuedAt = "2026-12-01T00:00:00+08:00", expiresAt, updatesUntil,
    };

    [Fact]
    public void Reads_a_file_signed_by_the_node_tool()
    {
        var license = LicenseFile.Open(Encoding.UTF8.GetBytes(NodeFile), new Dictionary<string, byte[]> { [NodeKeyId] = Convert.FromBase64String(NodePublicKey) });
        Assert.Equal((Edition.Business, "測試商行", 3, 1, (DateOnly?)null), (license.Edition, license.Licensee, license.Seats, license.Books, license.ExpiresAt));
    }

    [Fact]
    public void Reads_every_field()
    {
        var l = LicenseFile.Open(Sign(Payload()), Trusted);
        Assert.Equal(("LL-1", Edition.Pro, "大成商行", "04595257", 3, 2), (l.LicenseId, l.Edition, l.Licensee, l.TaxId, l.Seats, l.Books));
        Assert.Equal((new DateOnly(2027, 12, 31), new DateOnly(2027, 12, 31)), (l.ExpiresAt!.Value, l.UpdatesUntil!.Value));
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 16, 0, 0, TimeSpan.Zero), l.IssuedAt);
    }

    [Fact]
    public void Subscriptions_expire_after_their_last_day_and_perpetual_ones_never()
    {
        var sub = LicenseFile.Open(Sign(Payload()), Trusted);
        Assert.Equal(Edition.Pro, sub.EditionOn(new DateOnly(2027, 12, 31)));
        Assert.Equal(Edition.Trial, sub.EditionOn(new DateOnly(2028, 1, 1)));
        var perpetual = LicenseFile.Open(Sign(Payload(expiresAt: null)), Trusted);
        Assert.False(perpetual.IsExpired(new DateOnly(2099, 1, 1)));
    }

    [Theory]
    [InlineData("trial")]
    [InlineData("enterprise")]
    [InlineData("")]
    public void Unknown_editions_are_invalid(string edition) =>
        Assert.Equal("LICENSE_INVALID", Assert.Throws<LicenseException>(() => LicenseFile.Open(Sign(Payload(edition)), Trusted)).Code);

    [Fact]
    public void Bad_fields_are_invalid()
    {
        Assert.Equal("LICENSE_INVALID", Assert.Throws<LicenseException>(() => LicenseFile.Open(Sign(Payload(seats: 0)), Trusted)).Code);
        Assert.Equal("LICENSE_INVALID", Assert.Throws<LicenseException>(() => LicenseFile.Open(Sign(Payload(expiresAt: "31/12/2027")), Trusted)).Code);
        Assert.Equal("LICENSE_INVALID", Assert.Throws<LicenseException>(() => LicenseFile.Open(Sign(new { licenseId = "x" }), Trusted)).Code);
        Assert.Equal("LICENSE_INVALID", Assert.Throws<LicenseException>(() => LicenseFile.Open([], Trusted)).Code);
        Assert.Equal("LICENSE_INVALID", Assert.Throws<LicenseException>(() => LicenseFile.Open("{}"u8, Trusted)).Code);
        Assert.Equal("LICENSE_INVALID", Assert.Throws<LicenseException>(() => LicenseFile.Open(new byte[LicenseFile.MaxFileBytes + 1], Trusted)).Code);
    }

    [Fact]
    public void Signatures_are_checked()
    {
        Assert.Equal("LICENSE_UNTRUSTED", Assert.Throws<LicenseException>(() => LicenseFile.Open(Sign(Payload(), keyId: "k2"), Trusted)).Code);
        var other = new Ed25519PrivateKeyParameters(new SecureRandom());
        Assert.Equal("LICENSE_SIGNATURE_INVALID", Assert.Throws<LicenseException>(() => LicenseFile.Open(Sign(Payload(), key: other), Trusted)).Code);

        // Any changed byte inside the signed parts fails.
        var good = Sign(Payload());
        var text = Encoding.UTF8.GetString(good);
        foreach (var field in new[] { "payload", "signature" })
        {
            var i = text.IndexOf($"\"{field}\":\"", StringComparison.Ordinal) + field.Length + 8;
            var bad = (byte[])good.Clone();
            bad[i] = bad[i] == (byte)'A' ? (byte)'B' : (byte)'A';
            Assert.Throws<LicenseException>(() => LicenseFile.Open(bad, Trusted));
        }
        var broken = Encoding.UTF8.GetBytes(text.Replace("\"signature\":\"", "\"signature\":\"!!"));
        Assert.Equal("LICENSE_SIGNATURE_INVALID", Assert.Throws<LicenseException>(() => LicenseFile.Open(broken, Trusted)).Code);
    }

    [Fact]
    public void Production_keys_are_raw_ed25519_public_keys()
    {
        Assert.NotEmpty(LicenseSigningKeys.Production);
        Assert.All(LicenseSigningKeys.Production, k => Assert.Equal(32, k.Value.Length));
        // The closed beta licences are signed with this key; removing it would turn every tester back into a trial.
        Assert.Contains("dev-2026-12-15", LicenseSigningKeys.Production.Keys);
    }

    [Fact]
    public void Seats_and_books_are_limited_only_when_licensed()
    {
        LicenseGuard.EnsureCanAddUser(LicenseLimits.None, 999);
        LicenseGuard.EnsureCanAddBook(LicenseLimits.None, 999);
        var limits = new LicenseLimits(3, 1);
        LicenseGuard.EnsureCanAddUser(limits, 2);
        LicenseGuard.EnsureCanAddBook(limits, 0);
        Assert.Equal(LicenseGuard.SeatLimitCode, Assert.Throws<LicenseLimitException>(() => LicenseGuard.EnsureCanAddUser(limits, 3)).Code);
        Assert.Equal(LicenseGuard.BookLimitCode, Assert.Throws<LicenseLimitException>(() => LicenseGuard.EnsureCanAddBook(limits, 1)).Code);
    }
}
