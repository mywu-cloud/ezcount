using System.Globalization;

namespace LittleLedger.Core.Accounting;

public enum PeriodStatus
{
    Open,
    Closed,
}

/// <summary>A calendar month, written YYYY-MM in the API.</summary>
public readonly record struct YearMonth(int Year, int Month) : IComparable<YearMonth>
{
    public static bool TryParse(string? text, out YearMonth value)
    {
        value = default;
        if (text is null || text.Length != 7 || text[4] != '-') return false;
        if (!DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
        value = new YearMonth(d.Year, d.Month);
        return true;
    }

    public static YearMonth Of(DateOnly date) => new(date.Year, date.Month);

    public DateOnly FirstDay => new(Year, Month, 1);
    public DateOnly LastDay => FirstDay.AddMonths(1).AddDays(-1);
    public YearMonth Next => Of(FirstDay.AddMonths(1));
    public YearMonth Previous => Of(FirstDay.AddMonths(-1));

    /// <summary>民國年 label used in messages, e.g. 115/11.</summary>
    public string Roc => $"{Year - 1911}/{Month:00}";

    public int CompareTo(YearMonth other) => (Year * 12 + Month).CompareTo(other.Year * 12 + other.Month);
    public static bool operator <(YearMonth a, YearMonth b) => a.CompareTo(b) < 0;
    public static bool operator >(YearMonth a, YearMonth b) => a.CompareTo(b) > 0;
    public static bool operator <=(YearMonth a, YearMonth b) => a.CompareTo(b) <= 0;
    public static bool operator >=(YearMonth a, YearMonth b) => a.CompareTo(b) >= 0;

    public override string ToString() => $"{Year:0000}-{Month:00}";
}

/// <summary>Balance of one 損益 account over the fiscal year, for the year-end closing entry.</summary>
public sealed record AccountBalance(Guid AccountId, AccountCategory Category, decimal Debit, decimal Credit);

/// <summary>
/// 月結關帳 (B7). Months close in order from the start month, and reopen in reverse order, so the
/// closed months are always one unbroken run. Closing the last month of the fiscal year also
/// produces the year-end closing entry (年結結轉): every 收入／費用 account is brought to zero
/// against 累積盈虧. The entry is type <see cref="EntryType.Closing"/>, so it does not count
/// toward the trial limit; reopening voids it and closing again makes a new one.
/// </summary>
public static class PeriodRules
{
    /// <summary>The year-end closing entry offsets against this account (looked up by name).</summary>
    public const string RetainedEarningsAccountName = "累積盈虧";

    public const int MaxReasonLength = 200;

    /// <summary>The months a company can close: from its start month up to the last month that has ended.</summary>
    public static IReadOnlyList<YearMonth> Months(YearMonth start, DateOnly today)
    {
        var list = new List<YearMonth>();
        for (var m = start; m.LastDay < today; m = m.Next) list.Add(m);
        return list;
    }

    public static void EnsureCanClose(YearMonth target, YearMonth start, DateOnly today, IReadOnlySet<YearMonth> closed)
    {
        if (target < start)
            throw Invalid("BEFORE_START_PERIOD", "月份早於啟用月份", $"本帳套從 {start.Roc} 開始記帳，{target.Roc} 不需要關帳。");
        if (closed.Contains(target))
            throw Conflict("PERIOD_ALREADY_CLOSED", "這個月已經關帳", $"{target.Roc} 已經關帳。");
        if (target.LastDay >= today)
            throw Conflict("PERIOD_NOT_ENDED", "這個月還沒結束", $"{target.Roc} 要到 {target.Next.Roc}/01 起才能關帳。");
        for (var m = start; m < target; m = m.Next)
        {
            if (!closed.Contains(m))
                throw Conflict("PERIOD_CLOSE_ORDER", "請依月份順序關帳", $"{m.Roc} 還沒關帳，請先關帳 {m.Roc}，再關帳 {target.Roc}。");
        }
    }

    public static void EnsureCanReopen(YearMonth target, IReadOnlySet<YearMonth> closed)
    {
        if (!closed.Contains(target))
            throw Conflict("PERIOD_NOT_CLOSED", "這個月沒有關帳", $"{target.Roc} 目前未關帳，不需要反關帳。");
        var later = closed.Where(m => m > target).DefaultIfEmpty().Max();
        if (later > target)
            throw Conflict("PERIOD_REOPEN_ORDER", "請從最後一個關帳月份開始反關帳",
                $"{later.Roc} 也已關帳，請先反關帳 {later.Roc}，再反關帳 {target.Roc}。");
    }

    /// <summary>Unposted work dated in the month blocks closing: post it, return it and delete it, or move its date.</summary>
    public static void EnsureNothingUnposted(YearMonth target, int unpostedEntries, int unpostedDocuments)
    {
        if (unpostedEntries == 0 && unpostedDocuments == 0) return;
        var parts = new List<string>();
        if (unpostedEntries > 0) parts.Add($"{unpostedEntries} 張未過帳傳票");
        if (unpostedDocuments > 0) parts.Add($"{unpostedDocuments} 張未過帳單據");
        throw Conflict("PERIOD_HAS_UNPOSTED", "還有未過帳的資料",
            $"{target.Roc} 還有{string.Join("、", parts)}（草稿或待審核）。請先過帳或刪除，再關帳。");
    }

    /// <summary>The month that ends the fiscal year (fiscal start 1 → December).</summary>
    public static bool IsFiscalYearEnd(YearMonth month, int fiscalStartMonth) => month.Month == (fiscalStartMonth + 10) % 12 + 1;

    /// <summary>First day of the fiscal year that contains <paramref name="month"/>.</summary>
    public static DateOnly FiscalYearStart(YearMonth month, int fiscalStartMonth)
    {
        if (fiscalStartMonth is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(fiscalStartMonth));
        var year = month.Month >= fiscalStartMonth ? month.Year : month.Year - 1;
        return new DateOnly(year, fiscalStartMonth, 1);
    }

    /// <summary>
    /// Lines of the year-end closing entry: each 收入／費用 account with a balance is reversed, the
    /// difference (本期損益) goes to <paramref name="retainedEarningsAccountId"/>. Empty when there is nothing to close.
    /// </summary>
    public static IReadOnlyList<JournalLineInput> ClosingLines(IEnumerable<AccountBalance> balances, Guid retainedEarningsAccountId)
    {
        var lines = new List<JournalLineInput>();
        var net = 0m; // debit minus credit of the lines so far
        foreach (var b in balances.Where(b => b.Category is AccountCategory.Revenue or AccountCategory.Expense)
                     .GroupBy(b => b.AccountId)
                     .Select(g => (Id: g.Key, Balance: Cents(g.Sum(x => x.Debit) - g.Sum(x => x.Credit))))
                     .Where(x => x.Balance != 0)
                     .OrderBy(x => x.Id))
        {
            if (b.Balance > 0) lines.Add(new JournalLineInput(b.Id, 0m, b.Balance, ClosingMemo));
            else lines.Add(new JournalLineInput(b.Id, -b.Balance, 0m, ClosingMemo));
            net -= b.Balance;
        }
        if (lines.Count == 0) return lines;
        // net > 0: revenue exceeded expenses (profit), so credit 累積盈虧; net < 0: a loss, so debit it.
        if (net > 0) lines.Add(new JournalLineInput(retainedEarningsAccountId, 0m, net, "本期損益轉入累積盈虧"));
        else if (net < 0) lines.Add(new JournalLineInput(retainedEarningsAccountId, -net, 0m, "本期損益轉入累積盈虧"));
        return lines;
    }

    public const string ClosingMemo = "年結結轉損益";

    /// <summary>Ledger amounts already have at most 2 decimals; this only fixes the scale (80000.0 → 80000.00).</summary>
    private static decimal Cents(decimal amount) => amount + 0.00m;

    public static string EntryMemo(DateOnly fiscalStart, YearMonth end) =>
        $"年結結轉 {YearMonth.Of(fiscalStart).Roc}～{end.Roc} 損益";

    private static AccountingRuleException Invalid(string code, string title, string detail) => new(code, title, detail);

    private static AccountingRuleException Conflict(string code, string title, string detail) =>
        new(code, title, detail, RuleViolationKind.Conflict);
}
