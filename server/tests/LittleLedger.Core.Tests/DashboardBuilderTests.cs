using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Reports;

namespace LittleLedger.Core.Tests;

public class DashboardBuilderTests
{
    private static ReportAccount Acct(string code, string name, AccountCategory c) =>
        new(Guid.NewGuid(), code, name, c, null, true, c is AccountCategory.Asset or AccountCategory.Expense ? Side.Debit : Side.Credit);

    private static readonly ReportAccount Cash = Acct("1111", "現金", AccountCategory.Asset);
    private static readonly ReportAccount InputVat = Acct("1281", "進項稅額", AccountCategory.Asset);
    private static readonly ReportAccount OutputVat = Acct("2182", "銷項稅額", AccountCategory.Liability);
    private static readonly ReportAccount Sales = Acct("4111", "銷貨收入", AccountCategory.Revenue);
    private static readonly ReportAccount Returns = Acct("4171", "銷貨退回", AccountCategory.Revenue);
    private static readonly ReportAccount Rent = Acct("6252", "租金支出", AccountCategory.Expense);
    private static readonly ReportAccount Interest = Acct("7111", "利息收入", AccountCategory.Revenue);
    private static readonly ReportAccount Retained = Acct("3351", "累積盈虧", AccountCategory.Equity);
    private static readonly ReportAccount[] Chart = [Cash, InputVat, OutputVat, Sales, Returns, Rent, Interest, Retained];

    private static LedgerLine L(string date, ReportAccount a, decimal debit, decimal credit, EntryType type = EntryType.Transfer) =>
        new(Guid.NewGuid(), "x", DateOnly.Parse(date), type, "", 1, a.Id, null, null, null, debit, credit);

    private static readonly List<LedgerLine> Lines =
    [
        L("2026-11-03", Cash, 10500, 0), L("2026-11-03", Sales, 0, 10000), L("2026-11-03", OutputVat, 0, 500),
        L("2026-11-10", Returns, 1000, 0), L("2026-11-10", OutputVat, 50, 0), L("2026-11-10", Cash, 0, 1050),
        L("2026-11-20", Rent, 4000, 0), L("2026-11-20", InputVat, 200, 0), L("2026-11-20", Cash, 0, 4200),
        L("2026-11-30", Cash, 12.5m, 0), L("2026-11-30", Interest, 0, 12.5m),
        L("2026-12-02", Rent, 300, 0), L("2026-12-02", Cash, 0, 300),
        L("2026-11-30", Sales, 10000, 0, EntryType.Closing), L("2026-11-30", Retained, 0, 10000, EntryType.Closing),
    ];

    [Fact]
    public void Month_figures_match_the_income_statement()
    {
        var nov = DashboardBuilder.Month(Chart, Lines, new YearMonth(2026, 11));
        Assert.Equal(("2026-11", 9012.50m, 4000.00m, 5012.50m), (nov.Month, nov.Income, nov.Expense, nov.Net));

        var report = ReportBuilder.IncomeStatement("x", Chart, Lines, new ReportOptions(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)));
        var net = report.Rows.Single(r => r.Cells[1].Text == "本期淨利（淨損）").Cells[2].Amount;
        Assert.Equal(nov.Net, net);
    }

    [Fact]
    public void Trend_covers_six_months_oldest_first()
    {
        var trend = DashboardBuilder.Trend(Chart, Lines, new YearMonth(2026, 12));
        Assert.Equal(["2026-07", "2026-08", "2026-09", "2026-10", "2026-11", "2026-12"], trend.Select(t => t.Month));
        Assert.Equal(300m, trend[^1].Expense);
        Assert.Equal(0m, trend[0].Income);
        Assert.Equal("2026-01", DashboardBuilder.Trend(Chart, Lines, new YearMonth(2026, 6))[0].Month);
    }

    [Theory]
    [InlineData("2026-01-15", "2026-01-01", "2026-02-28")]
    [InlineData("2026-02-28", "2026-01-01", "2026-02-28")]
    [InlineData("2026-12-06", "2026-11-01", "2026-12-31")]
    [InlineData("2028-04-30", "2028-03-01", "2028-04-30")]
    public void Vat_period_is_two_months(string date, string from, string to) =>
        Assert.Equal((DateOnly.Parse(from), DateOnly.Parse(to)), DashboardBuilder.VatPeriod(DateOnly.Parse(date)));

    [Fact]
    public void Vat_estimate_is_output_minus_input_for_401_and_403_only()
    {
        var vat = DashboardBuilder.Vat(Chart, Lines, new DateOnly(2026, 12, 6), VatType.General401)!;
        Assert.Equal((450m, 200m, 250m), (vat.Output, vat.Input, vat.Payable));
        Assert.Equal(new DateOnly(2026, 11, 1), vat.PeriodFrom);
        Assert.NotNull(DashboardBuilder.Vat(Chart, Lines, new DateOnly(2026, 12, 6), VatType.Mixed403));
        Assert.Null(DashboardBuilder.Vat(Chart, Lines, new DateOnly(2026, 12, 6), VatType.Small));
        Assert.Null(DashboardBuilder.Vat(Chart, Lines, new DateOnly(2026, 12, 6), VatType.Exempt));
        Assert.Null(DashboardBuilder.Vat([Cash, Sales], Lines, new DateOnly(2026, 12, 6), VatType.General401));
        // A new period starts at zero; more input than output is 留抵 (negative).
        var jan = DashboardBuilder.Vat(Chart, [L("2027-01-05", InputVat, 80, 0), L("2027-01-05", Cash, 0, 80)], new DateOnly(2027, 1, 6), VatType.General401)!;
        Assert.Equal(-80m, jan.Payable);
    }
}
