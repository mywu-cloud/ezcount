using System.Security.Cryptography;
using System.Text;

namespace LittleLedger.Api.Security;

public static class AuthTokens
{
    public const string AccessPrefix = "lla_";
    public const string RefreshPrefix = "llr_";
    public const string ChallengePrefix = "llc_";

    public static string New(string prefix) =>
        prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Only token hashes are stored, so a copied database cannot be used to log in.</summary>
    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
