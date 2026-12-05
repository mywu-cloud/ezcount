using LittleLedger.Core.Accounting;
using static LittleLedger.Core.Accounting.EntryAction;
using static LittleLedger.Core.Accounting.EntryStatus;

namespace LittleLedger.Core.Tests;

public class JournalEngineTests
{
    private sealed record Acct(string Code, string Name, bool IsPostable, bool IsActive) : IAccountInfo;

    private static readonly Guid Cash = Guid.NewGuid();
    private static readonly Guid Rent = Guid.NewGuid();
    private static readonly Guid Header = Guid.NewGuid();
    private static readonly Guid Closed = Guid.NewGuid();

    private static readonly IReadOnlyDictionary<Guid, IAccountInfo> Accounts = new Dictionary<Guid, IAccountInfo>
    {
        [Cash] = new Acct("1111", "現金", true, true),
        [Rent] = new Acct("6252", "租金支出", true, true),
        [Header] = new Acct("111", "現金及約當現金", false, true),
        [Closed] = new Acct("1112", "零用金", true, false),
    };

    private static JournalLineInput Dr(decimal amount, Guid? account = null) => new(account ?? Rent, amount, 0);
    private static JournalLineInput Cr(decimal amount, Guid? account = null) => new(account ?? Cash, 0, amount);

    private static AccountingRuleException Rule(Action act) => Assert.Throws<AccountingRuleException>(act);

    // ---------- lines ----------

    [Fact]
    public void Valid_lines_pass_even_when_unbalanced()
    {
        JournalEngine.ValidateLines([Dr(1000m), Cr(1000m)], Accounts);
        JournalEngine.ValidateLines([Dr(1000m), Cr(999m)], Accounts); // drafts may be unbalanced
    }

    [Theory]
    [InlineData(-1, 0, "負數")]
    [InlineData(0, 0, "其中一邊")]
    [InlineData(5, 5, "其中一邊")]
    [InlineData(0.005, 0, "小數點後 2 位")]
    public void Each_line_has_one_positive_side_in_cents(decimal debit, decimal credit, string message)
    {
        var e = Rule(() => JournalEngine.ValidateLines([new JournalLineInput(Rent, debit, credit), Cr(1m)], Accounts));
        Assert.Equal("INVALID_LINE", e.Code);
        Assert.Contains("第 1 列", e.Message);
        Assert.Contains(message, e.Message);
        Assert.Equal(RuleViolationKind.Invalid, e.Kind);
    }

    [Fact]
    public void Line_count_amount_and_memo_limits()
    {
        Assert.Equal("ENTRY_TOO_FEW_LINES", Rule(() => JournalEngine.ValidateLines([Dr(1m)], Accounts)).Code);
        Assert.Equal("ENTRY_TOO_MANY_LINES", Rule(() => JournalEngine.ValidateLines(Enumerable.Repeat(Dr(1m), 501).ToList(), Accounts)).Code);
        Assert.Equal("INVALID_LINE", Rule(() => JournalEngine.ValidateLines([Dr(JournalEngine.MaxLineAmount + 1), Cr(1m)], Accounts)).Code);
        Assert.Equal("INVALID_LINE", Rule(() => JournalEngine.ValidateLines([Dr(1m) with { Memo = new string('x', 201) }, Cr(1m)], Accounts)).Code);
    }

    [Fact]
    public void Lines_must_use_existing_active_detail_accounts()
    {
        Assert.Equal("ACCOUNT_NOT_FOUND", Rule(() => JournalEngine.ValidateLines([Dr(1m, Guid.NewGuid()), Cr(1m)], Accounts)).Code);
        var header = Rule(() => JournalEngine.ValidateLines([Dr(1m), Cr(1m, Header)], Accounts));
        Assert.Equal("ACCOUNT_NOT_POSTABLE", header.Code);
        Assert.StartsWith("第 2 列：", header.Message);
        Assert.Equal("ACCOUNT_INACTIVE", Rule(() => JournalEngine.ValidateLines([Dr(1m, Closed), Cr(1m)], Accounts)).Code);
    }

    // ---------- balance ----------

    [Fact]
    public void Balanced_entries_pass_and_report_totals()
    {
        var totals = JournalEngine.EnsureBalanced([Dr(600m), Dr(400.50m), Cr(1000.50m)]);
        Assert.Equal(1000.50m, totals.Debit);
        Assert.True(totals.IsBalanced);
        Assert.Equal(0, totals.Difference);
    }

    [Fact]
    public void Unbalanced_entries_are_refused_with_the_difference()
    {
        var e = Rule(() => JournalEngine.EnsureBalanced([Dr(12345m), Cr(12000m)]));
        Assert.Equal("UNBALANCED_ENTRY", e.Code);
        Assert.Contains("NT$ 12,345", e.Message);
        Assert.Contains("相差 NT$ 345", e.Message);

        Assert.Equal("UNBALANCED_ENTRY", Rule(() => JournalEngine.EnsureBalanced([new JournalLineInput(Rent, 0, 0), new JournalLineInput(Cash, 0, 0)])).Code);
    }

    // ---------- workflow ----------

    public static TheoryData<EntryStatus, EntryAction, bool, EntryStatus> Allowed => new()
    {
        { Draft, Update, false, Draft },
        { Draft, Delete, false, Draft },
        { Draft, Submit, false, Pending },
        { Pending, Return, false, Draft },
        { Pending, Return, true, Draft },
        { Pending, Approve, false, Pending },
        { Pending, Post, true, Posted },
        { Posted, EntryAction.Void, true, EntryStatus.Void },
    };

    [Theory]
    [MemberData(nameof(Allowed))]
    public void Allowed_transitions(EntryStatus from, EntryAction action, bool approved, EntryStatus to) =>
        Assert.Equal(to, JournalEngine.Transition(from, action, approved));

    [Theory]
    [InlineData(Pending, Update, "退回")]
    [InlineData(Pending, Delete, "退回")]
    [InlineData(Posted, Update, "作廢")]
    [InlineData(Posted, Delete, "作廢")]
    [InlineData(EntryStatus.Void, EntryAction.Void, "已作廢")]
    [InlineData(EntryStatus.Void, Update, "已作廢")]
    [InlineData(Draft, EntryAction.Void, "直接刪除")]
    [InlineData(Draft, Post, "先送審")]
    [InlineData(Draft, Approve, "先送審")]
    [InlineData(Posted, Post, "已過帳")]
    [InlineData(Posted, Submit, "已過帳")]
    [InlineData(Pending, Submit, "重新整理")]
    public void Forbidden_transitions_explain_why(EntryStatus from, EntryAction action, string message)
    {
        var e = Rule(() => JournalEngine.Transition(from, action, approved: true));
        Assert.Equal(RuleViolationKind.Conflict, e.Kind);
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Posting_needs_approval_and_approval_happens_once()
    {
        Assert.Equal("ENTRY_NOT_APPROVED", Rule(() => JournalEngine.Transition(Pending, Post, approved: false)).Code);
        Assert.Equal("ENTRY_ALREADY_APPROVED", Rule(() => JournalEngine.Transition(Pending, Approve, approved: true)).Code);
    }

    // ---------- numbering ----------

    [Fact]
    public void Entry_numbers_are_monthly_and_continuous()
    {
        var day = new DateOnly(2026, 12, 5);
        Assert.Equal("2026120001", JournalEngine.NextEntryNumber(day, null));
        Assert.Equal("2026120042", JournalEngine.NextEntryNumber(day, "2026120041"));
        Assert.Equal("202612", JournalEngine.EntryNumberPrefix(day));
        Assert.Equal("ENTRY_NUMBER_EXHAUSTED", Rule(() => JournalEngine.NextEntryNumber(day, "2026129999")).Code);
        Assert.Throws<ArgumentException>(() => JournalEngine.NextEntryNumber(day, "2026110005"));
        Assert.Throws<ArgumentException>(() => JournalEngine.NextEntryNumber(day, "202612000X"));
    }

    // ---------- periods and types ----------

    [Fact]
    public void Dates_before_the_start_month_or_in_closed_periods_are_refused()
    {
        static bool NoneClosed(int y, int m) => false;
        JournalEngine.EnsurePeriodOpen(new DateOnly(2026, 1, 1), "2026-01", NoneClosed);

        var early = Rule(() => JournalEngine.EnsurePeriodOpen(new DateOnly(2025, 12, 31), "2026-01", NoneClosed));
        Assert.Equal("BEFORE_START_PERIOD", early.Code);
        Assert.Contains("115/01", early.Message);

        var closed = Rule(() => JournalEngine.EnsurePeriodOpen(new DateOnly(2026, 3, 15), "2026-01", (y, m) => y == 2026 && m == 3));
        Assert.Equal("PERIOD_CLOSED", closed.Code);
        Assert.Equal(RuleViolationKind.Conflict, closed.Kind);
        Assert.Contains("115/03", closed.Message);
    }

    [Fact]
    public void Opening_and_closing_entries_do_not_count_toward_the_trial()
    {
        Assert.True(JournalEngine.CountsTowardTrial(EntryType.Payment));
        Assert.True(JournalEngine.CountsTowardTrial(EntryType.Transfer));
        Assert.False(JournalEngine.CountsTowardTrial(EntryType.Opening));
        Assert.False(JournalEngine.CountsTowardTrial(EntryType.Closing));
        JournalEngine.EnsureManualType(EntryType.Opening);
        Assert.Equal("ENTRY_TYPE_SYSTEM_ONLY", Rule(() => JournalEngine.EnsureManualType(EntryType.Closing)).Code);
    }
}

public class RoundingRulesTests
{
    [Theory]
    [InlineData(1.005, 1.01)]
    [InlineData(1.004, 1.00)]
    [InlineData(-1.005, -1.01)]
    [InlineData(2.675, 2.68)]
    public void Money_rounds_half_away_from_zero(decimal input, decimal expected) => Assert.Equal(expected, RoundingRules.Money(input));

    [Theory]
    [InlineData(0.5, 1)]
    [InlineData(1.5, 2)]
    [InlineData(2.5, 3)]
    [InlineData(-2.5, -3)]
    [InlineData(2.49, 2)]
    public void Whole_dollars_are_not_bankers_rounding(decimal input, decimal expected) => Assert.Equal(expected, RoundingRules.WholeDollars(input));

    [Fact]
    public void Tax_is_rounded_to_whole_dollars()
    {
        Assert.Equal(50m, RoundingRules.Tax(1000m, 0.05m));
        Assert.Equal(1m, RoundingRules.Tax(10m, 0.05m));   // 0.5 → 1
        Assert.Equal(0m, RoundingRules.Tax(9m, 0.05m));    // 0.45 → 0
        Assert.Equal(617m, RoundingRules.Tax(12345m, 0.05m)); // 617.25
    }

    [Fact]
    public void Money_check_and_display()
    {
        Assert.True(RoundingRules.IsMoney(12.34m));
        Assert.False(RoundingRules.IsMoney(12.345m));
        Assert.Equal("NT$ 12,345", RoundingRules.Display(12345m));
        Assert.Equal("NT$ 1,234.50", RoundingRules.Display(1234.5m));
        Assert.Equal("NT$ (12,345)", RoundingRules.Display(-12345m));
        Assert.Equal("NT$ 0", RoundingRules.Display(0m));
    }
}
