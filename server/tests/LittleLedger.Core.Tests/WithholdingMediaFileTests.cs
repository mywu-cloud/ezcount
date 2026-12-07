using System.Text;
using LittleLedger.Core.Withholding;

namespace LittleLedger.Core.Tests;

/// <summary>B6: 年度扣繳媒體檔 per docs/specs/withholding-u8-114.md.</summary>
public class WithholdingMediaFileTests
{
    private static readonly MediaFiler Filer = new("E02", "12345675", "小帳房商行", "高雄市新興區中正四路 1 號", "王小明", "1234F5678",
        "陳會計", "07-1234567", "acct@example.com", SlipIssueMethod.Electronic);

    private static MediaPayment Pay(IncomeType type, string id, string name, string date, decimal gross, decimal tax, string? detail,
        string? from = null, string? to = null, bool posted = true, string docNo = "P2026120001") =>
        new(docNo, type, id, name, "高雄市苓雅區四維三路 2 號", DateOnly.Parse(date), from ?? date[..7], to ?? date[..7], gross, tax, detail, posted);

    private static string[] Lines(MediaResult r)
    {
        var text = new UTF8Encoding(false, true).GetString(r.Content);
        Assert.EndsWith("\r\n", text);
        return text[..^2].Split("\r\n");
    }

    [Fact]
    public void Writes_slips_then_one_return_per_category_then_the_filer()
    {
        var r = WithholdingMediaFile.Build(2026, Filer,
        [
            Pay(IncomeType.Rent, "F131104093", "王房東", "2026-11-05", 25000, 2500, "A01010000001", docNo: "P2026110001"),
            Pay(IncomeType.Rent, "F131104093", "王房東", "2026-12-05", 25000, 2500, "A01010000001", docNo: "P2026120002"),
            Pay(IncomeType.Professional, "A123456789", "林會計師", "2026-12-05", 30000, 3000, "11", docNo: "P2026120001"),
            Pay(IncomeType.SalaryNonFixed, "A123456789", "林會計師", "2026-03-10", 20000, 0, null, docNo: "P2026030001"),
        ], new DateOnly(2027, 1, 15));

        Assert.True(r.Ok, string.Join("; ", r.Problems.Select(p => p.Message)));
        Assert.Equal("12345675.115.U8", r.FileName);
        Assert.NotEqual(0xEF, r.Content[0]); // no BOM
        var lines = Lines(r);
        Assert.Equal(
        [
            "E02|00000000|12345675||9A|A123456789|0|30000|3000|27000|11|||B||115|林會計師|高雄市苓雅區四維三路 2 號|1151211512|||||||2|||||0115|",
            "E02|00000001|12345675||50|A123456789|0|20000|0|20000||||B||115|林會計師|高雄市苓雅區四維三路 2 號|1150311503|0||||||2|||||0115|",
            "E02|00000002|12345675||51|F131104093|0|50000|5000|45000|A01010000001|||B||115|王房東|高雄市苓雅區四維三路 2 號|1151111512|||||||2|||||0115|",
            "E02|ZZ000001|12345675|9|1|1|2|1|1|30000|3000|1234F5678||||115|1160115|00000000|00000000|||||||",
            "E02|ZZ000001|12345675|9|1|1|3||1|20000|0|1234F5678||||115|1160115|00000001|00000001|||||||",
            "E02|ZZ000001|12345675|9|1|1|5|1|1|50000|5000|1234F5678||||115|1160115|00000002|00000002|||||||",
            "E02||12345675|1|小帳房商行|高雄市新興區中正四路 1 號|王小明|陳會計|07-1234567|acct@example.com|1234F5678||1||N||N|王小明",
        ], lines);
        Assert.Equal(32, lines[0].Split('|').Length);
        Assert.Equal(26, lines[3].Split('|').Length);
        Assert.Equal(18, lines[^1].Split('|').Length);
    }

    [Fact]
    public void Only_payments_of_the_year_are_reported()
    {
        var r = WithholdingMediaFile.Build(2026, Filer,
        [
            Pay(IncomeType.Professional, "A123456789", "林會計師", "2026-12-05", 30000, 3000, "11"),
            Pay(IncomeType.Professional, "A123456789", "林會計師", "2025-12-05", 30000, 3000, "11", docNo: "P2025120001"),
        ], new DateOnly(2027, 1, 5));
        Assert.Single(r.Slips);
        Assert.Equal(30000m, r.Slips[0].Gross);
    }

    [Fact]
    public void Problems_are_reported_instead_of_a_broken_file()
    {
        var r = WithholdingMediaFile.Build(2026, Filer with { TaxOfficeCode = "Z99", Address = new string('路', 27), UnitTaxRegNo = "12345678" },
        [
            Pay(IncomeType.Professional, "A123456789", "林會計師", "2026-12-05", 30000, 3000, null),
            Pay(IncomeType.Rent, "F131104093", "王|房東", "2026-12-05", 25000, 2500, "12345", docNo: "P2026120002"),
            Pay(IncomeType.Other, "F131104093", "王房東", "2026-12-06", 5000, 0, "8Z", posted: false, docNo: "P2026120003"),
        ], new DateOnly(2027, 1, 5));
        Assert.False(r.Ok);
        Assert.Empty(r.Content);
        var fields = r.Problems.Select(p => p.Field).ToHashSet();
        Assert.Superset(new HashSet<string> { "taxOfficeCode", "companyAddress", "unitTaxRegNo", "detailCode", "payeeName", "status" }, fields);
        Assert.Contains(r.Problems, p => p.DocNo == "P2026120003" && p.Message.Contains("過帳"));
    }

    [Fact]
    public void A_year_without_payments_has_nothing_to_file()
    {
        var r = WithholdingMediaFile.Build(2026, Filer, [], new DateOnly(2027, 1, 5));
        Assert.Contains(r.Problems, p => p.Field == "year");
    }

    [Theory]
    [InlineData(IncomeType.Professional, "11", true)]
    [InlineData(IncomeType.Professional, "9", false)]
    [InlineData(IncomeType.Professional, "98", false)]
    [InlineData(IncomeType.Royalty, "98", true)]
    [InlineData(IncomeType.Royalty, "11", false)]
    [InlineData(IncomeType.Other, "8Z", true)]
    [InlineData(IncomeType.Other, "90", false)]
    [InlineData(IncomeType.Rent, "A01010000001", true)]
    [InlineData(IncomeType.Rent, "1A1010000001", false)]
    [InlineData(IncomeType.Rent, null, false)]
    [InlineData(IncomeType.SalaryNonFixed, null, true)]
    [InlineData(IncomeType.Interest, "EMP001", true)]
    [InlineData(IncomeType.Prize, "有中文", false)]
    public void Detail_code_rules_per_format(IncomeType type, string? code, bool ok) =>
        Assert.Equal(ok, WithholdingCodes.CheckDetailCode(type, code) is null);

    [Fact]
    public void Code_tables_are_well_formed()
    {
        Assert.Equal(82, WithholdingCodes.TaxOffices.Count);
        Assert.All(WithholdingCodes.TaxOffices, o => Assert.Matches("^[A-Z][0-9]{2}$", o.Code));
        Assert.Equal(WithholdingCodes.TaxOffices.Count, WithholdingCodes.TaxOffices.Select(o => o.Code).Distinct().Count());
        Assert.All(WithholdingCodes.ProfessionalKinds, k => Assert.Null(WithholdingCodes.CheckDetailCode(IncomeType.Professional, k.Code)));
        Assert.True(WithholdingCodes.IsUnitTaxRegNo("1234F5678"));
        Assert.False(WithholdingCodes.IsUnitTaxRegNo("1234X5678"));
    }
}
