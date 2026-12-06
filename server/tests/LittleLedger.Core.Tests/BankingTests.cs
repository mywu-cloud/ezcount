using System.Text;
using LittleLedger.Core.Banking;
using LittleLedger.Core.Validation;

namespace LittleLedger.Core.Tests;

public class BankingTests
{
    [Theory]
    [InlineData("1151205", "2026-12-05")]
    [InlineData("115/12/05", "2026-12-05")]
    [InlineData("115.12.5", "2026-12-05")]
    [InlineData("2026/12/05", "2026-12-05")]
    [InlineData("20261205", "2026-12-05")]
    [InlineData(" 115-1-2 ", "2026-01-02")]
    public void Roc_dates_parse(string input, string expected) => Assert.Equal(DateOnly.Parse(expected), RocDate.Parse(input));

    [Theory]
    [InlineData("1150230")]
    [InlineData("合計")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("115/13/01")]
    public void Bad_dates_are_null(string? input) => Assert.Null(RocDate.Parse(input));

    [Fact]
    public void Separate_withdrawal_and_deposit_columns_with_roc_dates()
    {
        const string csv = """
            帳號：123-45-678901
            交易日期,摘要,支出金額,存入金額,餘額,備註
            115/12/01,"房租,12月","25,000",,"75,000",
            115/12/03,貨款 大成商行,,"30,000.00","105,000",
            115/12/04,手續費,15,,"104,985",
            合計,,"25,015","30,000",,
            """;
        var r = BankStatementCsv.Parse(csv);
        Assert.Equal(3, r.Rows.Count);
        Assert.Equal(new StatementRow(3, new DateOnly(2026, 12, 1), "房租,12月", -25000m, 75000m), r.Rows[0]);
        Assert.Equal(30000m, r.Rows[1].Amount);
        Assert.Equal(-15m, r.Rows[2].Amount);
        Assert.Single(r.Errors);
        Assert.Contains("第 6 列", r.Errors[0]);
    }

    [Fact]
    public void Signed_amount_column_and_other_spellings()
    {
        var r = BankStatementCsv.Parse("日期,說明,金額\r\n2026-12-01,轉入,1000\r\n2026-12-02,轉出,(200)\r\n2026-12-03,扣款,300-\r\n2026-12-04,零,0\r\n2026-12-05,怪,abc\r\n");
        Assert.Equal([1000m, -200m, -300m], r.Rows.Select(x => x.Amount));
        Assert.Equal(2, r.Errors.Count);
    }

    [Fact]
    public void Unusable_files_explain_why()
    {
        Assert.Contains("找不到標題列", BankStatementCsv.Parse("a,b,c\n1,2,3").Errors[0]);
        Assert.Contains("同時有「支出」與「存入」", BankStatementCsv.Parse("日期,摘要,存入\n115/12/01,x,1").Errors[0]);
        var both = BankStatementCsv.Parse("日期,支出,存入,餘額\n115/12/01,1,2,x\n115/12/02,1,,y");
        Assert.Contains("同時有支出與存入", both.Errors[0]);
        Assert.Contains("餘額「y」看不懂", both.Errors[1]);
        Assert.Null(both.Rows.Single().Balance);
        Assert.Contains("支出或存入金額看不懂", BankStatementCsv.Parse("日期,支出,存入\n115/12/01,-1,").Errors[0]);
        Assert.Contains("超過範圍", BankStatementCsv.Parse("日期,金額\n115/12/01,1.234").Errors[0]);
    }

    [Fact]
    public void Big5_and_utf8_bom_are_decoded()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var text = "日期,摘要,金額\n115/12/01,房租,-25000\n";
        Assert.Equal(text, BankStatementCsv.Decode(Encoding.GetEncoding(950).GetBytes(text)));
        Assert.Equal(text, BankStatementCsv.Decode([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)]));
        Assert.Equal(-25000m, BankStatementCsv.Parse(BankStatementCsv.Decode(Encoding.GetEncoding(950).GetBytes(text))).Rows[0].Amount);
    }

    [Fact]
    public void Quoted_fields_hold_quotes_and_line_breaks_and_long_text_is_cut()
    {
        var r = BankStatementCsv.Parse($"日期,摘要,金額\n115/12/01,\"他說\"\"好\"\"\n換行\",1\n115/12/02,{new string('x', 300)},2");
        Assert.Equal("他說\"好\"\n換行", r.Rows[0].Description);
        Assert.Equal(200, r.Rows[1].Description.Length);
    }

    [Fact]
    public void Matching_needs_equal_amounts_within_three_days_one_to_one()
    {
        var l1 = new MatchLine(Guid.NewGuid(), new DateOnly(2026, 12, 5), -25000m);
        var l2 = new MatchLine(Guid.NewGuid(), new DateOnly(2026, 12, 6), -25000m);
        var l3 = new MatchLine(Guid.NewGuid(), new DateOnly(2026, 12, 6), 30000m);
        var far = new MatchCandidate(Guid.NewGuid(), "Q2026120001", new DateOnly(2026, 12, 1), -25000m);
        var near = new MatchCandidate(Guid.NewGuid(), "Q2026120002", new DateOnly(2026, 12, 8), -25000m);
        var close = new MatchCandidate(Guid.NewGuid(), "Q2026120003", new DateOnly(2026, 12, 5), -25000m);
        var wrongSign = new MatchCandidate(Guid.NewGuid(), "Q2026120004", new DateOnly(2026, 12, 6), 25000m);

        var m = BankMatching.Match([l2, l1, l3], [far, near, close, wrongSign]);
        Assert.Equal(close.Id, m[l1.Id]); // closest date
        Assert.Equal(near.Id, m[l2.Id]);  // 2 days, the 4-day-old one is too far
        Assert.False(m.ContainsKey(l3.Id));
        Assert.Equal(2, m.Count);
    }

    [Fact]
    public void Account_numbers_are_normalized_and_masked()
    {
        Assert.Equal("12345678901", BankMatching.NormalizeAccountNo(" 123-45-678901 "));
        Assert.Null(BankMatching.NormalizeAccountNo("12345"));
        Assert.Null(BankMatching.NormalizeAccountNo("12345a7890"));
        Assert.Null(BankMatching.NormalizeAccountNo(null));
        Assert.Equal("****8901", BankMatching.Mask("8901"));
    }
}
