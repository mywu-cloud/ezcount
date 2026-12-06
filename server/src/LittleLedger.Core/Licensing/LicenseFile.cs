using System.Globalization;
using System.Text.Json;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;

namespace LittleLedger.Core.Licensing;

public sealed class LicenseException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// 正式授權 (T2, 01-product-and-trial.md 授權與升級): a signed licence file (.lllic), checked offline.
/// Envelope {"keyId", "payload": base64(JSON), "signature": base64(Ed25519 over the payload bytes)} —
/// the same shape as the tax-parameter packages. Payload:
/// {"licenseId", "edition": "personal|business|pro", "licensee", "taxId"?, "seats", "books",
///  "issuedAt", "expiresAt"? (null = 買斷制 perpetual), "updatesUntil"? (法規更新到期日)}.
/// </summary>
public sealed record LicenseFile(
    string LicenseId, Edition Edition, string Licensee, string? TaxId, int Seats, int Books,
    DateTimeOffset IssuedAt, DateOnly? ExpiresAt, DateOnly? UpdatesUntil)
{
    public const int MaxFileBytes = 64 * 1024;

    private sealed record Envelope(string? KeyId, string? Payload, string? Signature);

    private sealed record Payload(
        string? LicenseId, string? Edition, string? Licensee, string? TaxId, int? Seats, int? Books,
        DateTimeOffset? IssuedAt, string? ExpiresAt, string? UpdatesUntil);

    /// <summary>Verifies the signature against <paramref name="trustedKeys"/> (keyId → raw public key) and reads the payload.</summary>
    public static LicenseFile Open(ReadOnlySpan<byte> file, IReadOnlyDictionary<string, byte[]> trustedKeys)
    {
        if (file.Length == 0 || file.Length > MaxFileBytes)
            throw new LicenseException("LICENSE_INVALID", "這不是小帳房的授權檔，請確認收到的檔案（副檔名 .lllic）。");
        Envelope? envelope;
        try { envelope = JsonSerializer.Deserialize<Envelope>(file, JsonSerializerOptions.Web); }
        catch (JsonException) { envelope = null; }
        if (envelope?.KeyId is null || envelope.Payload is null || envelope.Signature is null)
            throw new LicenseException("LICENSE_INVALID", "這不是小帳房的授權檔，請確認收到的檔案（副檔名 .lllic）。");
        if (!trustedKeys.TryGetValue(envelope.KeyId, out var publicKey))
            throw new LicenseException("LICENSE_UNTRUSTED", "授權檔的簽章金鑰不受信任，請使用小帳房寄給您的授權檔。");

        byte[] payloadBytes, signature;
        try
        {
            payloadBytes = Convert.FromBase64String(envelope.Payload);
            signature = Convert.FromBase64String(envelope.Signature);
        }
        catch (FormatException)
        {
            throw new LicenseException("LICENSE_SIGNATURE_INVALID", "授權檔內容損壞，請重新下載或聯絡客服。");
        }
        if (!Ed25519Signature.Verify(publicKey, payloadBytes, signature))
            throw new LicenseException("LICENSE_SIGNATURE_INVALID", "授權檔簽章不符，檔案可能被修改或損壞，請重新下載或聯絡客服。");

        Payload? p;
        try { p = JsonSerializer.Deserialize<Payload>(payloadBytes, JsonSerializerOptions.Web); }
        catch (JsonException) { p = null; }
        Edition edition = default;
        if (p?.LicenseId is not { Length: > 0 and <= 64 } id || p.Licensee is not { Length: > 0 and <= 200 } licensee ||
            p.IssuedAt is null || p.Seats is not (> 0 and <= 10_000) || p.Books is not (> 0 and <= 10_000) ||
            !TryEdition(p.Edition, out edition) ||
            !TryDate(p.ExpiresAt, out var expires) || !TryDate(p.UpdatesUntil, out var updates))
            throw new LicenseException("LICENSE_INVALID", "授權檔缺少必要欄位，請聯絡客服重新發給。");
        return new LicenseFile(id, edition, licensee, p.TaxId, p.Seats.Value, p.Books.Value, p.IssuedAt.Value, expires, updates);
    }

    /// <summary>
    /// The edition this licence gives on <paramref name="today"/>: its own, or the trial once a
    /// subscription has expired (data is kept; only new records are limited again).
    /// </summary>
    public Edition EditionOn(DateOnly today) => IsExpired(today) ? Edition.Trial : Edition;

    public bool IsExpired(DateOnly today) => ExpiresAt is { } e && today > e;

    private static bool TryEdition(string? s, out Edition edition)
    {
        edition = s switch
        {
            "personal" => Edition.Personal,
            "business" => Edition.Business,
            "pro" => Edition.Pro,
            _ => Edition.Trial,
        };
        return edition != Edition.Trial;
    }

    /// <summary>Null or "yyyy-MM-dd".</summary>
    private static bool TryDate(string? s, out DateOnly? date)
    {
        date = null;
        if (s is null) return true;
        if (!DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
        date = d;
        return true;
    }
}

/// <summary>Public keys whose licence files are accepted (keyId → raw Ed25519 public key).</summary>
public static class LicenseSigningKeys
{
    /// <summary>
    /// Production keys. Empty until the publisher generates a key pair with tools/license/license.mjs
    /// and pastes the public key here; the private key never enters the repository.
    /// </summary>
    public static IReadOnlyDictionary<string, byte[]> Production { get; } = new Dictionary<string, byte[]>();
}

/// <summary>What a licensed edition allows: users (席次) and company books (帳套數). Null means not limited (trial uses TrialLimits).</summary>
public sealed record LicenseLimits(int? Seats, int? Books)
{
    public static readonly LicenseLimits None = new(null, null);
}

/// <summary>Seat and book limits of a licensed edition, checked like the trial limits (inside the creating transaction).</summary>
public static class LicenseGuard
{
    public const string SeatLimitCode = "LICENSE_SEAT_LIMIT";
    public const string BookLimitCode = "LICENSE_BOOK_LIMIT";

    public static void EnsureCanAddUser(LicenseLimits limits, int existingUsers)
    {
        if (limits.Seats is { } seats && existingUsers >= seats)
            throw new LicenseLimitException(SeatLimitCode, "已達授權的使用者人數",
                $"目前授權可建立 {seats} 位使用者。請停用不再使用的帳號，或聯絡我們增加席次。");
    }

    public static void EnsureCanAddBook(LicenseLimits limits, int existingBooks)
    {
        if (limits.Books is { } books && existingBooks >= books)
            throw new LicenseLimitException(BookLimitCode, "已達授權的公司帳套數",
                $"目前授權可建立 {books} 個公司帳套。請聯絡我們增加帳套數。");
    }
}

public sealed class LicenseLimitException(string code, string title, string detail) : Exception(detail)
{
    public string Code { get; } = code;
    public string Title { get; } = title;
}
