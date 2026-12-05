using System.Security.Cryptography;
using System.Text;

namespace LittleLedger.Core.Audit;

/// <summary>Content of one audit_log row that is covered by the hash chain.</summary>
public sealed record AuditRecord(
    Guid? CompanyId,
    Guid? UserId,
    DateTimeOffset At,
    string Device,
    string Action,
    string Entity,
    string? EntityId,
    string? Before,
    string? After);

/// <summary>
/// SHA-256 hash chain for audit_log: hash = SHA256(prev_hash + canonical fields).
/// The first row uses <see cref="Genesis"/> as its previous hash.
/// </summary>
public static class AuditHash
{
    public static readonly string Genesis = new('0', 64);

    public static string Compute(string prevHash, AuditRecord r)
    {
        // Unit separator (U+001F) between fields; null and empty are distinguished.
        static string F(string? v) => v is null ? "␀" : v;
        var canonical = string.Join('\u001f',
            prevHash,
            F(r.CompanyId?.ToString("D")),
            F(r.UserId?.ToString("D")),
            r.At.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"),
            r.Device,
            r.Action,
            r.Entity,
            F(r.EntityId),
            F(r.Before),
            F(r.After));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
