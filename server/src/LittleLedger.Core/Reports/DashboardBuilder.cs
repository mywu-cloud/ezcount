using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;

namespace LittleLedger.Core.Reports;

/// <summary>首頁待辦提醒的種類 (B9).</summary>
public enum TodoKind
{
    /// <summary>送審中、尚未審核的傳票與單據。</summary>
    ToApprove,
    /// <summary>已審核、尚未過帳。</summary>
    ToPost,
    /// <summary>草稿。</summary>
    Drafts,
    /// <summary>逾期的應收帳款（Amount＝金額，Count＝客戶數）。</summary>
    ReceivablesOverdue,
    /// <summary>還沒配對的銀行對帳單明細。</summary>
    StatementLinesUnmatched,
    /// <summary>本月以前還沒關帳的月份（Period＝最早的一個）。</summary>
    PeriodsOpen,
}

public sealed record MonthFigures(string Month, decimal Income, decimal Expense)
{
    public decimal Net => Income - Expense;
}

/// <summary>本期營業稅預估: 銷項稅額 minus 進項稅額 posted in the two-month filing period; negative is 留抵.</summary>
public sealed record VatEstimate(DateOnly PeriodFrom, DateOnly PeriodTo, decimal Output, decimal Input)
{
    public decimal Payable => Output - Input;
}

/// <summary>
/// 首頁儀表板 figures (B9). They use the same rules as the 綜合損益表 so the two agree to the dollar:
/// 收入 = every revenue account (營業收入＋營業外收益), 支出 = every expense account (成本、費用、營業外費損、所得稅),
/// both without <see cref="EntryType.Closing"/> entries, so 收入 − 支出 = 本期淨利.
/// </summary>
public static class DashboardBuilder
{
    public const int TrendMonths = 6;
    public const string OutputVatAccountName = "銷項稅額";
    public const string InputVatAccountName = "進項稅額";

    public static MonthFigures Month(IEnumerable<ReportAccount> accounts, IReadOnlyList<LedgerLine> lines, YearMonth month)
    {
        var category = accounts.ToDictionary(a => a.Id, a => a.Category);
        decimal income = 0, expense = 0;
        foreach (var l in lines)
        {
            if (l.EntryType == EntryType.Closing || l.Date < month.FirstDay || l.Date > month.LastDay) continue;
            if (!category.TryGetValue(l.AccountId, out var c)) continue;
            if (c == AccountCategory.Revenue) income += l.Credit - l.Debit;
            else if (c == AccountCategory.Expense) expense += l.Debit - l.Credit;
        }
        return new MonthFigures(month.ToString(), income + 0.00m, expense + 0.00m);
    }

    /// <summary>The last <see cref="TrendMonths"/> months ending with <paramref name="month"/>, oldest first.</summary>
    public static IReadOnlyList<MonthFigures> Trend(IEnumerable<ReportAccount> accounts, IReadOnlyList<LedgerLine> lines, YearMonth month)
    {
        var list = accounts.ToList();
        var result = new List<MonthFigures>(TrendMonths);
        var m = month;
        for (var i = 0; i < TrendMonths - 1; i++) m = m.Previous;
        for (var i = 0; i < TrendMonths; i++, m = m.Next) result.Add(Month(list, lines, m));
        return result;
    }

    /// <summary>The two-month 營業稅 filing period (1–2月, 3–4月 …) that contains <paramref name="date"/>.</summary>
    public static (DateOnly From, DateOnly To) VatPeriod(DateOnly date)
    {
        var first = (date.Month - 1) / 2 * 2 + 1;
        var from = new DateOnly(date.Year, first, 1);
        return (from, from.AddMonths(2).AddDays(-1));
    }

    /// <summary>Null when the company does not file 401／403 or has no 銷項稅額／進項稅額 accounts.</summary>
    public static VatEstimate? Vat(IEnumerable<ReportAccount> accounts, IReadOnlyList<LedgerLine> lines, DateOnly today, VatType vatType)
    {
        if (vatType is not (VatType.General401 or VatType.Mixed403)) return null;
        var list = accounts.Where(a => a.IsPostable).ToList();
        var output = list.Where(a => a.Name == OutputVatAccountName).Select(a => a.Id).ToHashSet();
        var input = list.Where(a => a.Name == InputVatAccountName).Select(a => a.Id).ToHashSet();
        if (output.Count == 0 && input.Count == 0) return null;
        var (from, to) = VatPeriod(today);
        var inPeriod = lines.Where(l => l.Date >= from && l.Date <= to && l.EntryType != EntryType.Closing).ToList();
        return new VatEstimate(from, to,
            inPeriod.Where(l => output.Contains(l.AccountId)).Sum(l => l.Credit - l.Debit) + 0.00m,
            inPeriod.Where(l => input.Contains(l.AccountId)).Sum(l => l.Debit - l.Credit) + 0.00m);
    }
}
