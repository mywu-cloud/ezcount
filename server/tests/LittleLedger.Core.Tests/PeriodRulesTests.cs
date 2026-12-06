using LittleLedger.Core.Accounting;

namespace LittleLedger.Core.Tests;

public class PeriodRulesTests
{
    private static readonly YearMonth Jan = new(2026, 1);
    private static readonly DateOnly Today = new(2026, 12, 5);

    private static HashSet<YearMonth> ClosedThrough(int month) => Enumerable.Range(1, month).Select(m => new YearMonth(2026, m)).ToHashSet();

    [Theory]
    [InlineData("2026-11", true)]
    [InlineData("2026-1", false)]
    [InlineData("2026-13", false)]
    [InlineData("2026/11", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Parses_year_month(string? text, bool ok)
    {
        Assert.Equal(ok, YearMonth.TryParse(text, out var m));
        if (ok) Assert.Equal("2026-11", m.ToString());
    }

    [Fact]
    public void Year_month_arithmetic_and_labels()
    {
        var dec = new YearMonth(2026, 12);
        Assert.Equal(new YearMonth(2027, 1), dec.Next);
        Assert.Equal(new YearMonth(2026, 11), dec.Previous);
        Assert.Equal(new DateOnly(2026, 12, 31), dec.LastDay);
        Assert.Equal(new DateOnly(2028, 2, 29), new YearMonth(2028, 2).LastDay);
        Assert.Equal("115/12", dec.Roc);
        Assert.True(Jan < dec);
        Assert.Equal(new YearMonth(2026, 3), YearMonth.Of(new DateOnly(2026, 3, 31)));
    }

    [Fact]
    public void Months_run_from_the_start_to_the_last_ended_month()
    {
        var months = PeriodRules.Months(new YearMonth(2026, 9), Today);
        Assert.Equal(["2026-09", "2026-10", "2026-11"], months.Select(m => m.ToString()));
        Assert.Empty(PeriodRules.Months(new YearMonth(2027, 1), Today));
        Assert.Single(PeriodRules.Months(new YearMonth(2026, 11), new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public void Close_checks_start_order_and_month_end()
    {
        PeriodRules.EnsureCanClose(Jan, Jan, Today, new HashSet<YearMonth>());
        PeriodRules.EnsureCanClose(new YearMonth(2026, 11), Jan, Today, ClosedThrough(10));

        Assert.Equal("BEFORE_START_PERIOD", Assert.Throws<AccountingRuleException>(() =>
            PeriodRules.EnsureCanClose(new YearMonth(2025, 12), Jan, Today, new HashSet<YearMonth>())).Code);
        var order = Assert.Throws<AccountingRuleException>(() => PeriodRules.EnsureCanClose(new YearMonth(2026, 3), Jan, Today, ClosedThrough(1)));
        Assert.Equal(("PERIOD_CLOSE_ORDER", RuleViolationKind.Conflict), (order.Code, order.Kind));
        Assert.Contains("115/02", order.Message);
        Assert.Equal("PERIOD_NOT_ENDED", Assert.Throws<AccountingRuleException>(() =>
            PeriodRules.EnsureCanClose(new YearMonth(2026, 12), Jan, Today, ClosedThrough(11))).Code);
        Assert.Equal("PERIOD_NOT_ENDED", Assert.Throws<AccountingRuleException>(() =>
            PeriodRules.EnsureCanClose(new YearMonth(2026, 11), Jan, new DateOnly(2026, 11, 30), ClosedThrough(10))).Code);
        Assert.Equal("PERIOD_ALREADY_CLOSED", Assert.Throws<AccountingRuleException>(() =>
            PeriodRules.EnsureCanClose(new YearMonth(2026, 5), Jan, Today, ClosedThrough(5))).Code);
    }

    [Fact]
    public void Reopen_goes_backwards_from_the_last_closed_month()
    {
        PeriodRules.EnsureCanReopen(new YearMonth(2026, 5), ClosedThrough(5));
        var order = Assert.Throws<AccountingRuleException>(() => PeriodRules.EnsureCanReopen(new YearMonth(2026, 3), ClosedThrough(5)));
        Assert.Equal("PERIOD_REOPEN_ORDER", order.Code);
        Assert.Contains("115/05", order.Message);
        Assert.Equal("PERIOD_NOT_CLOSED", Assert.Throws<AccountingRuleException>(() =>
            PeriodRules.EnsureCanReopen(new YearMonth(2026, 6), ClosedThrough(5))).Code);
    }

    [Fact]
    public void Unposted_work_blocks_closing()
    {
        PeriodRules.EnsureNothingUnposted(Jan, 0, 0);
        var e = Assert.Throws<AccountingRuleException>(() => PeriodRules.EnsureNothingUnposted(Jan, 2, 1));
        Assert.Equal("PERIOD_HAS_UNPOSTED", e.Code);
        Assert.Contains("2 張未過帳傳票、1 張未過帳單據", e.Message);
        Assert.DoesNotContain("單據", Assert.Throws<AccountingRuleException>(() => PeriodRules.EnsureNothingUnposted(Jan, 1, 0)).Message);
    }

    [Theory]
    [InlineData(1, 12, true)]
    [InlineData(1, 11, false)]
    [InlineData(7, 6, true)]
    [InlineData(7, 12, false)]
    [InlineData(12, 11, true)]
    public void Fiscal_year_end(int fiscalStart, int month, bool end) =>
        Assert.Equal(end, PeriodRules.IsFiscalYearEnd(new YearMonth(2026, month), fiscalStart));

    [Fact]
    public void Fiscal_year_start()
    {
        Assert.Equal(new DateOnly(2026, 1, 1), PeriodRules.FiscalYearStart(new YearMonth(2026, 12), 1));
        Assert.Equal(new DateOnly(2025, 7, 1), PeriodRules.FiscalYearStart(new YearMonth(2026, 6), 7));
        Assert.Equal(new DateOnly(2026, 7, 1), PeriodRules.FiscalYearStart(new YearMonth(2026, 7), 7));
        Assert.Throws<ArgumentOutOfRangeException>(() => PeriodRules.FiscalYearStart(Jan, 13));
    }

    private static readonly Guid Sales = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Rent = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid Interest = Guid.Parse("00000000-0000-0000-0000-000000000003");
    private static readonly Guid Cash = Guid.Parse("00000000-0000-0000-0000-000000000004");
    private static readonly Guid Retained = Guid.Parse("00000000-0000-0000-0000-000000000009");

    [Fact]
    public void Closing_lines_bring_income_and_expenses_to_zero_against_retained_earnings()
    {
        var lines = PeriodRules.ClosingLines(
        [
            new AccountBalance(Sales, AccountCategory.Revenue, 0m, 80000m),
            new AccountBalance(Sales, AccountCategory.Revenue, 500m, 0m), // a return
            new AccountBalance(Rent, AccountCategory.Expense, 30000m, 0m),
            new AccountBalance(Interest, AccountCategory.Revenue, 0m, 12.34m),
            new AccountBalance(Cash, AccountCategory.Asset, 50000m, 0m), // balance-sheet accounts stay
        ], Retained);

        Assert.Equal(
        [
            new JournalLineInput(Sales, 79500m, 0m, PeriodRules.ClosingMemo),
            new JournalLineInput(Rent, 0m, 30000m, PeriodRules.ClosingMemo),
            new JournalLineInput(Interest, 12.34m, 0m, PeriodRules.ClosingMemo),
            new JournalLineInput(Retained, 0m, 49512.34m, "本期損益轉入累積盈虧"),
        ], lines);
        JournalEngine.EnsureBalanced(lines);
    }

    [Fact]
    public void A_loss_is_debited_to_retained_earnings()
    {
        var lines = PeriodRules.ClosingLines(
        [
            new AccountBalance(Sales, AccountCategory.Revenue, 0m, 1000m),
            new AccountBalance(Rent, AccountCategory.Expense, 3000m, 0m),
        ], Retained);
        Assert.Equal(new JournalLineInput(Retained, 2000m, 0m, "本期損益轉入累積盈虧"), lines[^1]);
        JournalEngine.EnsureBalanced(lines);
    }

    [Fact]
    public void Nothing_to_close_gives_no_lines()
    {
        Assert.Empty(PeriodRules.ClosingLines([], Retained));
        Assert.Empty(PeriodRules.ClosingLines([new AccountBalance(Sales, AccountCategory.Revenue, 100m, 100m)], Retained));
        // Income exactly equal to expenses: both close, nothing goes to retained earnings.
        var even = PeriodRules.ClosingLines(
        [
            new AccountBalance(Sales, AccountCategory.Revenue, 0m, 100m),
            new AccountBalance(Rent, AccountCategory.Expense, 100m, 0m),
        ], Retained);
        Assert.Equal(2, even.Count);
        Assert.DoesNotContain(even, l => l.AccountId == Retained);
    }

    [Fact]
    public void Entry_memo_names_the_fiscal_year()
    {
        Assert.Equal("年結結轉 115/01～115/12 損益", PeriodRules.EntryMemo(new DateOnly(2026, 1, 1), new YearMonth(2026, 12)));
    }
}
