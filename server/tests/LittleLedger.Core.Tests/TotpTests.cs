using System.Text;
using LittleLedger.Core.Security;

namespace LittleLedger.Core.Tests;

public class TotpTests
{
    // RFC 6238 Appendix B, SHA-1 secret.
    private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59L, "94287082")]
    [InlineData(1111111109L, "07081804")]
    [InlineData(1111111111L, "14050471")]
    [InlineData(1234567890L, "89005924")]
    [InlineData(2000000000L, "69279037")]
    public void Matches_rfc6238_vectors(long unixSeconds, string expected)
    {
        var step = Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(unixSeconds));
        Assert.Equal(expected, Totp.Compute(RfcSecret, step, digits: 8));
    }

    [Fact]
    public void Verifies_current_and_adjacent_steps_only()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = Totp.StepAt(now);
        Assert.Equal(step, Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, step), now));
        Assert.Equal(step - 1, Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, step - 1), now));
        Assert.Equal(step + 1, Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, step + 1), now));
        Assert.Null(Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, step - 2), now));
        Assert.Null(Totp.Verify(RfcSecret, "12345", now));
        Assert.Null(Totp.Verify(RfcSecret, "abcdef", now));
        Assert.Null(Totp.Verify(RfcSecret, null, now));
    }

    [Fact]
    public void Refuses_a_step_that_was_already_used()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = Totp.StepAt(now);
        var code = Totp.Compute(RfcSecret, step);
        Assert.Null(Totp.Verify(RfcSecret, code, now, lastUsedStep: step));
    }

    [Fact]
    public void Accepts_codes_typed_with_a_space()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var code = Totp.Compute(RfcSecret, Totp.StepAt(now));
        Assert.NotNull(Totp.Verify(RfcSecret, code[..3] + " " + code[3..], now));
    }

    [Fact]
    public void Base32_round_trips_and_matches_rfc4648()
    {
        Assert.Equal("MZXW6YTBOI", Base32.Encode("foobar"u8));
        Assert.Equal("foobar"u8.ToArray(), Base32.Decode("mzxw6ytboi"));
        var secret = Totp.NewSecret();
        Assert.Equal(secret, Base32.Decode(Base32.Encode(secret)));
        Assert.Throws<FormatException>(() => Base32.Decode("1"));
    }

    [Fact]
    public void Builds_an_otpauth_uri()
    {
        var uri = Totp.ProvisioningUri("小帳房", "amy", Encoding.ASCII.GetBytes("12345678901234567890"));
        Assert.StartsWith("otpauth://totp/%E5%B0%8F%E5%B8%B3%E6%88%BF:amy?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", uri);
        Assert.Contains("period=30", uri);
    }
}
