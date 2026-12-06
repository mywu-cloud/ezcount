using System.Security.Cryptography;
using System.Text;

namespace LittleLedger.Core.Attachments;

/// <summary>
/// 附件 (B3, B10): receipts and supporting documents kept in the company book. A file is stored once per
/// book under its SHA-256 (<c>attachment_blobs</c>); each record that uses it gets a small link row.
/// The type is taken from the file's own first bytes, not from the name or the browser's claim.
/// </summary>
public static class AttachmentRules
{
    public const long MaxBytes = 10 * 1024 * 1024;
    public const int MaxPerRecord = 5;
    public const int MaxFileNameLength = 200;

    public static readonly IReadOnlyDictionary<string, string> Extensions = new Dictionary<string, string>
    {
        ["image/jpeg"] = ".jpg",
        ["image/png"] = ".png",
        ["image/webp"] = ".webp",
        ["image/heic"] = ".heic",
        ["application/pdf"] = ".pdf",
    };

    /// <summary>The file's type from its signature, or null when it is not one we accept.</summary>
    public static string? Sniff(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 8 && b[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "image/png";
        if (b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        if (b.Length >= 5 && b[..5].SequenceEqual("%PDF-"u8)) return "application/pdf";
        if (b.Length >= 12 && b[4..8].SequenceEqual("ftyp"u8))
        {
            var brand = Encoding.ASCII.GetString(b[8..12]);
            if (brand is "heic" or "heix" or "heim" or "heis" or "hevc" or "hevx" or "mif1" or "msf1") return "image/heic";
        }
        return null;
    }

    public static string Sha256Hex(ReadOnlySpan<byte> content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>A display name: no folders, no control characters, at most 200 characters, never empty.</summary>
    public static string CleanFileName(string? name, string mime)
    {
        var n = (name ?? "").Replace('\\', '/');
        n = n[(n.LastIndexOf('/') + 1)..];
        n = new string(n.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (n.Length == 0) n = "附件" + Extensions.GetValueOrDefault(mime, "");
        return n.Length > MaxFileNameLength ? n[^MaxFileNameLength..] : n;
    }
}
