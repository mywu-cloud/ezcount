using System.Globalization;
using System.Text.Json;
using LittleLedger.Core.Security;
using LittleLedger.Core.Serialization;

namespace LittleLedger.Core.TaxParams;

public sealed class TaxParamPackageException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Signed update package (.lltax): {"keyId", "payload": base64(JSON), "signature": base64(Ed25519
/// over the payload bytes)}. Signing the exact payload bytes avoids JSON canonicalization.
/// Payload: {"packageId", "issuedAt", "description", "params": [{key, value, effectiveFrom, effectiveTo, source}]}.
/// </summary>
public sealed record TaxParamPackage(string PackageId, DateTimeOffset IssuedAt, string Description, IReadOnlyList<TaxParam> Params)
{
    private sealed record Envelope(string? KeyId, string? Payload, string? Signature);
    private sealed record Payload(string? PackageId, DateTimeOffset? IssuedAt, string? Description, List<PayloadParam>? Params);
    private sealed record PayloadParam(string? Key, JsonElement Value, string? EffectiveFrom, string? EffectiveTo, string? Source);

    /// <summary>Verifies the signature against <paramref name="trustedKeys"/> (keyId → raw public key) and parses the payload.</summary>
    public static TaxParamPackage Open(ReadOnlySpan<byte> file, IReadOnlyDictionary<string, byte[]> trustedKeys)
    {
        Envelope? envelope;
        try { envelope = JsonSerializer.Deserialize<Envelope>(file, JsonSerializerOptions.Web); }
        catch (JsonException) { envelope = null; }
        if (envelope?.KeyId is null || envelope.Payload is null || envelope.Signature is null)
            throw new TaxParamPackageException("TAX_PACKAGE_INVALID", "這不是小帳房的法規參數更新包，請確認下載的檔案。");
        if (!trustedKeys.TryGetValue(envelope.KeyId, out var publicKey))
            throw new TaxParamPackageException("TAX_PACKAGE_UNTRUSTED", "更新包的簽章金鑰不受信任，請只使用官方網站下載的更新包。");

        byte[] payloadBytes, signature;
        try
        {
            payloadBytes = Convert.FromBase64String(envelope.Payload);
            signature = Convert.FromBase64String(envelope.Signature);
        }
        catch (FormatException)
        {
            throw new TaxParamPackageException("TAX_PACKAGE_INVALID", "更新包內容損壞，請重新下載。");
        }
        if (!Ed25519Signature.Verify(publicKey, payloadBytes, signature))
            throw new TaxParamPackageException("TAX_PACKAGE_SIGNATURE_INVALID", "更新包簽章不符，檔案可能被修改或損壞，請重新從官方網站下載。");

        var payload = JsonSerializer.Deserialize<Payload>(payloadBytes, JsonSerializerOptions.Web);
        if (payload?.PackageId is not { Length: > 0 and <= 50 } id || payload.IssuedAt is null || payload.Params is null)
            throw new TaxParamPackageException("TAX_PACKAGE_INVALID", "更新包缺少必要欄位。");

        var rows = payload.Params.Select(p =>
        {
            if (!TaxParamKeys.IsValidKey(p.Key) || string.IsNullOrWhiteSpace(p.Source) ||
                p.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Number ||
                !TryDate(p.EffectiveFrom, out var from) || (p.EffectiveTo is not null && !TryDate(p.EffectiveTo, out _)))
                throw new TaxParamPackageException("TAX_PACKAGE_INVALID", $"更新包的參數「{p.Key}」格式不正確。");
            TryDate(p.EffectiveTo, out var to);
            return new TaxParam(p.Key!, p.Value.GetRawText(), from, p.EffectiveTo is null ? null : to, p.Source!.Trim());
        }).ToList();
        return new TaxParamPackage(id, payload.IssuedAt.Value, payload.Description ?? "", rows);
    }

    private static bool TryDate(string? s, out DateOnly date) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}

/// <summary>Public keys whose packages are accepted (keyId → raw Ed25519 public key).</summary>
public static class TaxParamSigningKeys
{
    /// <summary>
    /// Production keys. Empty until the publisher generates a key pair with
    /// tools/tax-params/sign.mjs and pastes the public key here (see docs/00-decisions.md).
    /// </summary>
    public static IReadOnlyDictionary<string, byte[]> Production { get; } = new Dictionary<string, byte[]>();
}
