using LittleLedger.Core.Accounting;
using LittleLedger.Core.Reports;

namespace LittleLedger.Core.Tests;

public class ReportBuilderTests
{
    private const string Company = "小帳房測試有限公司";
    private static readonly DateOnly Jan1 = new(2026, 1, 1);
    private static readonly DateOnly Dec31 = new(2026, 12, 31);

    private static readonly Dictionary<string, ReportAccount> A = BuildChart();

    private static Dictionary<string, ReportAccount> BuildChart()
    {
        var list = new List<ReportAccount>();
        ReportAccount Add(string code, string name, AccountCategory c, string? parent, bool postable = true, Side? side = null)
        {
            var a = new ReportAccount(Guid.NewGuid(), code, name, c, parent is null ? null : list.First(x => x.Code == parent).Id, postable,
                side ?? (c is AccountCategory.Asset or AccountCategory.Expense ? Side.Debit : Side.Credit));
            list.Add(a);
            return a;
        }
        Add("1", "資產", AccountCategory.Asset, null, false);
        Add("111", "現金及約當現金", AccountCategory.Asset, "1", false);
        Add("1111", "現金", AccountCategory.Asset, "111");
        Add("114", "應收帳款", AccountCategory.Asset, "1", false);
        Add("1141", "應收帳款", AccountCategory.Asset, "114");
        Add("143", "房屋及建物", AccountCategory.Asset, "1", false);
        Add("1431", "房屋及建物", AccountCategory.Asset, "143");
        Add("1439", "累計折舊－房屋及建物", AccountCategory.Asset, "143", side: Side.Credit);
        Add("2", "負債", AccountCategory.Liability, null, false);
        Add("2141", "應付所得稅", AccountCategory.Liability, "2");
        Add("2411", "長期借款", AccountCategory.Liability, "2");
        Add("3", "權益", AccountCategory.Equity, null, false);
        Add("3111", "普通股股本", AccountCategory.Equity, "3");
        Add("3351", "累積盈虧", AccountCategory.Equity, "3");
        Add("4", "營業收入", AccountCategory.Revenue, null, false);
        Add("4111", "銷貨收入", AccountCategory.Revenue, "4");
        Add("4171", "銷貨退回", AccountCategory.Revenue, "4", side: Side.Debit);
        Add("5", "營業成本", AccountCategory.Expense, null, false);
        Add("5111", "銷貨成本", AccountCategory.Expense, "5");
        Add("6", "營業費用", AccountCategory.Expense, null, false);
        Add("6252", "租金支出", AccountCategory.Expense, "6");
        Add("6261", "折舊", AccountCategory.Expense, "6");
        Add("71", "營業外收益", AccountCategory.Revenue, null, false);
        Add("7111", "利息收入", AccountCategory.Revenue, "71");
        Add("81", "所得稅", AccountCategory.Expense, null, false);
        Add("8111", "所得稅費用", AccountCategory.Expense, "81");
        Add("9999", "其他收入", AccountCategory.Revenue, null); // a root outside the known layout
        return list.ToDictionary(a => a.Code);
    }

    private static int _no;

    private static IEnumerable<LedgerLine> Entry(string date, EntryType type, string memo, params (string Code, decimal Debit, decimal Credit, Guid? Partner)[] lines)
    {
        var id = Guid.NewGuid();
        var d = DateOnly.Parse(date);
        var no = $"{d:yyyyMM}{++_no:0000}";
        return lines.Select((l, i) => new LedgerLine(id, no, d, type, memo, (short)(i + 1), A[l.Code].Id, l.Partner, null, null, l.Debit, l.Credit));
    }

    private static readonly Guid Customer = Guid.NewGuid();

    private static List<LedgerLine> Year() =>
    [
        .. Entry("2026-01-01", EntryType.Opening, "期初開帳", ("1111", 100000, 0, null), ("3111", 0, 100000, null)),
        .. Entry("2026-03-10", EntryType.Transfer, "賒銷", ("1141", 50000, 0, Customer), ("4111", 0, 50000, null)),
        .. Entry("2026-03-15", EntryType.Transfer, "退回", ("4171", 2000, 0, null), ("1141", 0, 2000, Customer)),
        .. Entry("2026-04-01", EntryType.Payment, "進貨", ("5111", 20000, 0, null), ("1111", 0, 20000, null)),
        .. Entry("2026-05-01", EntryType.Payment, "房租", ("6252", 10000, 0, null), ("1111", 0, 10000, null)),
        .. Entry("2026-06-01", EntryType.Receipt, "利息", ("1111", 500, 0, null), ("7111", 0, 500, null)),
        .. Entry("2026-07-01", EntryType.Transfer, "購置房屋", ("1431", 60000, 0, null), ("2411", 0, 60000, null)),
        .. Entry("2026-08-31", EntryType.Transfer, "提列折舊", ("6261", 1000, 0, null), ("1439", 0, 1000, null)),
        .. Entry("2026-12-31", EntryType.Transfer, "估列所得稅", ("8111", 1500, 0, null), ("2141", 0, 1500, null)),
    ];

    private static List<LedgerLine> Closed() =>
    [
        .. Year(),
        .. Entry("2026-12-31", EntryType.Closing, "年結結轉", ("4111", 50000, 0, null), ("7111", 500, 0, null), ("4171", 0, 2000, null),
            ("5111", 0, 20000, null), ("6252", 0, 10000, null), ("6261", 0, 1000, null), ("8111", 0, 1500, null), ("3351", 0, 16000, null)),
    ];

    private static ReportOptions Range(DateOnly from, DateOnly to, CompareMode compare = CompareMode.None) => new(from, to, compare);

    private static decimal? Amount(ReportDocument d, string label, string column)
    {
        var col = d.Columns.ToList().FindIndex(c => c.Key == column);
        var row = d.Rows.First(r => r.Cells.Any(c => c.Text == label));
        return row.Cells[col].Amount;
    }

    // ---------- 試算表 ----------

    [Fact]
    public void Trial_balance_balances_and_splits_opening_and_period()
    {
        var tb = ReportBuilder.TrialBalance(Company, A.Values, Closed(), Range(new DateOnly(2026, 4, 1), Dec31));
        Assert.True(tb.Balanced);
        Assert.Equal("中華民國 115 年 4 月 1 日至 115 年 12 月 31 日", tb.PeriodText);
        Assert.Equal(100000m - 0m, Amount(tb, "現金", "openDebit")); // before April: only the opening entry touched cash
        Assert.Equal(500m, Amount(tb, "現金", "debit"));
        Assert.Equal(30000m, Amount(tb, "現金", "credit"));
        Assert.Equal(70500m, Amount(tb, "現金", "closeDebit"));
        Assert.Null(Amount(tb, "現金", "closeCredit"));
        Assert.Equal(50000m, Amount(tb, "銷貨收入", "openCredit")); // closed out in December
        Assert.Null(Amount(tb, "銷貨收入", "closeCredit"));
        Assert.Equal(16000m, Amount(tb, "累積盈虧", "closeCredit"));
        var total = tb.Rows[^1];
        Assert.Equal(RowStyle.Total, total.Style);
        Assert.Equal(total.Cells[4].Amount, total.Cells[5].Amount);
        Assert.Equal("150000.00", total.Cells[2].Amount!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        // 9999 has no activity: left out unless zero balances are asked for.
        Assert.DoesNotContain(tb.Rows, r => r.Cells[0].Text == "9999");
        Assert.Contains(ReportBuilder.TrialBalance(Company, A.Values, Closed(), Range(Jan1, Dec31) with { IncludeZero = true }).Rows,
            r => r.Cells[0].Text == "9999");
    }

    [Fact]
    public void Trial_balance_flags_an_imbalance()
    {
        var broken = Year().Append(new LedgerLine(Guid.NewGuid(), "x", Jan1, EntryType.Transfer, "", 1, A["1111"].Id, null, null, null, 1m, 0m)).ToList();
        Assert.False(ReportBuilder.TrialBalance(Company, A.Values, broken, Range(Jan1, Dec31)).Balanced);
    }

    // ---------- 綜合損益表 ----------

    [Fact]
    public void Income_statement_follows_the_statutory_layout_and_ignores_the_closing_entry()
    {
        var before = ReportBuilder.IncomeStatement(Company, A.Values, Year(), Range(Jan1, Dec31));
        var after = ReportBuilder.IncomeStatement(Company, A.Values, Closed(), Range(Jan1, Dec31));
        Assert.Equal(before.Rows.Select(r => r.Cells.Select(c => c.Amount)).SelectMany(x => x), after.Rows.Select(r => r.Cells.Select(c => c.Amount)).SelectMany(x => x));

        Assert.Equal(-2000m, Amount(after, "銷貨退回", "amount")); // contra account comes out negative
        Assert.Equal(48000m, Amount(after, "營業收入合計", "amount"));
        Assert.Equal(28000m, Amount(after, "營業毛利（毛損）", "amount"));
        Assert.Equal(17000m, Amount(after, "營業淨利（淨損）", "amount"));
        Assert.Equal(17500m, Amount(after, "稅前淨利（淨損）", "amount"));
        Assert.Equal(16000m, Amount(after, "本期淨利（淨損）", "amount"));
        Assert.Equal(100.00m, Amount(after, "營業收入合計", "percent"));
        Assert.Equal(33.33m, Amount(after, "本期淨利（淨損）", "percent"));
        Assert.Equal(["營業收入", "營業成本", "營業費用", "營業外收益", "所得稅費用"],
            after.Rows.Where(r => r.Style == RowStyle.Section).Select(r => r.Cells[1].Text));
        Assert.Equal(A["6252"].Id, after.Rows.First(r => r.Cells[1].Text == "租金支出").AccountId);
    }

    [Fact]
    public void Income_statement_compares_with_another_period()
    {
        var q2 = ReportBuilder.IncomeStatement(Company, A.Values, Year(), Range(new DateOnly(2026, 4, 1), new DateOnly(2026, 6, 30), CompareMode.PreviousPeriod));
        Assert.Equal(6, q2.Columns.Count);
        Assert.Equal("115/01/01–115/03/31", q2.Columns[4].Header);
        Assert.Equal(48000m, Amount(q2, "營業收入合計", "compareAmount"));
        Assert.Equal(0m, Amount(q2, "營業收入合計", "amount"));
        Assert.Null(Amount(q2, "營業收入合計", "percent")); // no revenue, no percentages
        Assert.Equal(-29500m, Amount(q2, "本期淨利（淨損）", "amount"));
        Assert.Equal(48000m, Amount(q2, "本期淨利（淨損）", "compareAmount"));
    }

    [Fact]
    public void Unknown_income_roots_fall_back_by_category()
    {
        var other = Entry("2026-02-01", EntryType.Receipt, "雜項", ("1111", 300, 0, null), ("9999", 0, 300, null)).ToList();
        var d = ReportBuilder.IncomeStatement(Company, A.Values, other, Range(Jan1, Dec31));
        Assert.Equal(300m, Amount(d, "營業外收益合計", "amount"));
        Assert.Equal(300m, Amount(d, "本期淨利（淨損）", "amount"));
    }

    // ---------- 資產負債表 ----------

    [Fact]
    public void Balance_sheet_balances_before_and_after_year_end()
    {
        foreach (var lines in new[] { Year(), Closed() })
        {
            var bs = ReportBuilder.BalanceSheet(Company, A.Values, lines, Range(Jan1, Dec31));
            Assert.True(bs.Balanced);
            Assert.Equal("中華民國 115 年 12 月 31 日", bs.PeriodText);
            Assert.Equal(118500m, Amount(bs, "流動資產合計", "amount"));
            Assert.Equal(-1000m, Amount(bs, "累計折舊－房屋及建物", "amount"));
            Assert.Equal(59000m, Amount(bs, "非流動資產合計", "amount"));
            Assert.Equal(177500m, Amount(bs, "資產總計", "amount"));
            Assert.Equal(1500m, Amount(bs, "流動負債合計", "amount"));
            Assert.Equal(60000m, Amount(bs, "非流動負債合計", "amount"));
            Assert.Equal(116000m, Amount(bs, "權益總計", "amount"));
            Assert.Equal(177500m, Amount(bs, "負債及權益總計", "amount"));
        }
        var closed = ReportBuilder.BalanceSheet(Company, A.Values, Closed(), Range(Jan1, Dec31));
        Assert.Equal(0m, Amount(closed, "本期損益", "amount"));
        Assert.Equal(16000m, Amount(closed, "累積盈虧", "amount"));
        var open = ReportBuilder.BalanceSheet(Company, A.Values, Year(), Range(Jan1, Dec31));
        Assert.Equal(16000m, Amount(open, "本期損益", "amount"));
        Assert.DoesNotContain(open.Rows, r => r.Cells[1].Text == "累積盈虧");
    }

    [Fact]
    public void Balance_sheet_compares_with_an_earlier_date()
    {
        var bs = ReportBuilder.BalanceSheet(Company, A.Values, Year(), Range(new DateOnly(2026, 7, 1), Dec31, CompareMode.PreviousPeriod));
        Assert.True(bs.Balanced);
        Assert.Equal("115/06/30", bs.Columns[4].Header);
        Assert.Equal(0m, Amount(bs, "非流動負債合計", "compareAmount"));
        Assert.Equal(118500m, Amount(bs, "資產總計", "compareAmount"));
        var lastYear = ReportBuilder.BalanceSheet(Company, A.Values, Year(), Range(Jan1, Dec31, CompareMode.PreviousYear));
        Assert.Equal("114/12/31", lastYear.Columns[4].Header);
        Assert.Equal(0m, Amount(lastYear, "資產總計", "compareAmount"));
        Assert.Null(Amount(lastYear, "資產總計", "comparePercent"));
    }

    // ---------- 帳簿 ----------

    [Fact]
    public void General_ledger_gives_opening_monthly_totals_and_running_balance()
    {
        var gl = ReportBuilder.GeneralLedger(Company, A.Values, Year(), Range(new DateOnly(2026, 2, 1), new DateOnly(2026, 6, 30)) with { AccountId = A["111"].Id });
        Assert.Equal(["1111 現金"], gl.Rows.Where(r => r.Style == RowStyle.Section).Select(r => r.Cells[0].Text));
        var months = gl.Rows.Where(r => r.Cells[1].Text == "本月合計").ToList();
        Assert.Equal(["115/04", "115/05", "115/06"], months.Select(r => r.Cells[0].Text));
        Assert.Equal((80000m, "借"), (months[0].Cells[5].Amount!.Value, months[0].Cells[4].Text));
        Assert.Equal((new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 30)), (months[0].DrillFrom!.Value, months[0].DrillTo!.Value));
        var total = gl.Rows.Single(r => r.Cells[1].Text == "本期合計");
        Assert.Equal((500m, 30000m, 70500m), (total.Cells[2].Amount!.Value, total.Cells[3].Amount!.Value, total.Cells[5].Amount!.Value));
        Assert.Equal(100000m, gl.Rows.Single(r => r.Cells[1].Text == "期初餘額").Cells[5].Amount);
    }

    [Fact]
    public void Subsidiary_ledger_lists_each_line_with_a_link_to_its_entry()
    {
        var sl = ReportBuilder.SubsidiaryLedger(Company, A.Values, Year(), Range(Jan1, Dec31) with { AccountId = A["1141"].Id });
        var lines = sl.Rows.Where(r => r.EntryId is not null).ToList();
        Assert.Equal(["賒銷", "退回"], lines.Select(r => r.Cells[2].Text));
        Assert.Equal(("借", 48000m), (lines[1].Cells[5].Text, lines[1].Cells[6].Amount!.Value));
        Assert.Null(lines[1].Cells[3].Amount);
        Assert.True(sl.Landscape);

        // Liability balances read 貸; a zero balance reads 平.
        var tax = ReportBuilder.SubsidiaryLedger(Company, A.Values, Year(), Range(Jan1, Dec31) with { AccountId = A["2141"].Id });
        Assert.Equal("貸", tax.Rows.Single(r => r.Cells[2].Text == "本期合計").Cells[5].Text);
        Assert.Equal("平", tax.Rows.Single(r => r.Cells[2].Text == "期初餘額").Cells[5].Text);

        // A partner filter keeps only that customer's lines, across accounts.
        var byCustomer = ReportBuilder.SubsidiaryLedger(Company, A.Values, Year(), Range(Jan1, Dec31) with { PartnerId = Customer });
        Assert.Equal(["1141 應收帳款"], byCustomer.Rows.Where(r => r.Style == RowStyle.Section).Select(r => r.Cells[0].Text));
    }

    // ---------- 帳齡 ----------

    [Fact]
    public void Aging_sorts_by_total_and_adds_a_total_row()
    {
        var d = ReportBuilder.ArAging(Company, Dec31,
        [
            new(Guid.NewGuid(), "小客戶", 30, [100m, 0m, 0m, 0m, 0m]),
            new(Guid.NewGuid(), "大客戶", 60, [1000m, 0m, 500m, 0m, 250m]),
            new(Guid.NewGuid(), "已收清", 30, [0m, 0m, 0m, 0m, 0m]),
        ]);
        Assert.Equal(["大客戶", "小客戶", "合計"], d.Rows.Select(r => r.Cells[0].Text));
        Assert.Equal(1850m, d.Rows[^1].Cells[7].Amount);
        Assert.Equal("60 天", d.Rows[0].Cells[1].Text);
        Assert.NotNull(d.Rows[0].PartnerId);
    }

    // ---------- dates ----------

    [Fact]
    public void Compare_ranges()
    {
        Assert.Null(ReportBuilder.CompareRange(Jan1, Dec31, CompareMode.None));
        Assert.Equal((new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)), ReportBuilder.CompareRange(Jan1, Dec31, CompareMode.PreviousYear));
        Assert.Equal((new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)),
            ReportBuilder.CompareRange(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), CompareMode.PreviousPeriod));
        Assert.Equal((new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)),
            ReportBuilder.CompareRange(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), CompareMode.PreviousPeriod));
        Assert.Equal((new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 10)),
            ReportBuilder.CompareRange(new DateOnly(2026, 3, 11), new DateOnly(2026, 3, 20), CompareMode.PreviousPeriod));
        Assert.Equal("115/03/01", ReportBuilder.Roc(new DateOnly(2026, 3, 1)));
        Assert.Equal("資產負債表", ReportBuilder.Title(ReportName.BalanceSheet));
    }

    [Fact]
    public void Percent_rounds_half_up()
    {
        Assert.Equal(33.33m, RoundingRules.Percent(1m, 3m));
        Assert.Equal(66.67m, RoundingRules.Percent(2m, 3m));
        Assert.Equal(0.01m, RoundingRules.Percent(1m, 20000m)); // 0.005 → 0.01
        Assert.Null(RoundingRules.Percent(1m, 0m));
    }
}
