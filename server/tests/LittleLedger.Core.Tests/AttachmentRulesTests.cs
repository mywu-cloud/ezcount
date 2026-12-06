using System.Text;
using LittleLedger.Core.Attachments;

namespace LittleLedger.Core.Tests;

public class AttachmentRulesTests
{
    private static byte[] Heif(string brand) => [0, 0, 0, 24, .. "ftyp"u8.ToArray(), .. Encoding.ASCII.GetBytes(brand), 0, 0, 0, 0];

    [Fact]
    public void Sniffs_the_accepted_types()
    {
        Assert.Equal("image/jpeg", AttachmentRules.Sniff([0xFF, 0xD8, 0xFF, 0xDB]));
        Assert.Equal("image/png", AttachmentRules.Sniff([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]));
        Assert.Equal("image/webp", AttachmentRules.Sniff([.. "RIFF"u8.ToArray(), 1, 2, 3, 4, .. "WEBPVP8 "u8.ToArray()]));
        Assert.Equal("application/pdf", AttachmentRules.Sniff("%PDF-1.4"u8));
        Assert.Equal("image/heic", AttachmentRules.Sniff(Heif("heic")));
        Assert.Equal("image/heic", AttachmentRules.Sniff(Heif("mif1")));
    }

    [Theory]
    [InlineData(new byte[] { 0x4D, 0x5A, 0x90, 0 })]          // Windows program
    [InlineData(new byte[] { 0x50, 0x4B, 0x03, 0x04 })]       // zip / docx
    [InlineData(new byte[] { 0x89, 0x50, 0x4E })]             // cut-off PNG
    [InlineData(new byte[] { })]
    public void Rejects_everything_else(byte[] bytes) => Assert.Null(AttachmentRules.Sniff(bytes));

    [Fact]
    public void Video_in_an_iso_box_is_not_heic() => Assert.Null(AttachmentRules.Sniff(Heif("mp42")));

    [Fact]
    public void Hash_is_lower_case_sha256()
    {
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", AttachmentRules.Sha256Hex([]));
        Assert.Equal(64, AttachmentRules.Sha256Hex("abc"u8).Length);
    }

    [Theory]
    [InlineData(@"C:\Users\me\收據.jpg", "image/jpeg", "收據.jpg")]
    [InlineData("/home/me/a.pdf", "application/pdf", "a.pdf")]
    [InlineData("  ", "application/pdf", "附件.pdf")]
    [InlineData(null, "image/png", "附件.png")]
    [InlineData("a\u0000b\u001F.png", "image/png", "ab.png")]
    public void Cleans_file_names(string? name, string mime, string expected) => Assert.Equal(expected, AttachmentRules.CleanFileName(name, mime));

    [Fact]
    public void Long_names_keep_their_end()
    {
        var name = new string('x', 300) + ".pdf";
        var clean = AttachmentRules.CleanFileName(name, "application/pdf");
        Assert.Equal(AttachmentRules.MaxFileNameLength, clean.Length);
        Assert.EndsWith(".pdf", clean);
    }
}
