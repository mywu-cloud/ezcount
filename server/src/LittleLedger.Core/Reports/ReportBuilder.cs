using LittleLedger.Core.Accounting;

namespace LittleLedger.Core.Reports;

/// <summary>A customer's open receivables split into aging buckets (未到期, 1–30, 31–60, 61–90, 超過 90 天).</summary>
public sealed record AgingInputRow(Guid PartnerId, string PartnerName, int PaymentTermsDays, IReadOnlyList<decimal> Buckets);

/// <summary>
/// The B8 reports, built in memory from accounts and posted lines. All sums are done here in
/// <c>decimal</c>, never in SQL, so every database gives the same figures to the dollar (SQLite keeps
/// amounts as text). Lines passed in must be posted; the builders filter by date themselves.
///
/// Conventions:
/// <list type="bullet">
/// <item>試算表、總分類帳、明細分類帳 include every posted entry, the 年結結轉 entry too.</item>
/// <item>綜合損益表 leaves out <see cref="EntryType.Closing"/> entries (B7), otherwise a closed year shows zero.</item>
/// <item>資產負債表 shows 本期損益 as the balance of every 收入／費用 account up to the date; after 年結 it is zero
/// and the profit sits in 累積盈虧.</item>
/// <item>Revenue is shown credit minus debit, expenses debit minus credit, so contra accounts come out negative.</item>
/// </list>
/// </summary>
public static class ReportBuilder
{
    public static string Title(ReportName name) => name switch
    {
        ReportName.TrialBalance => "試算表",
        ReportName.BalanceSheet => "資產負債表",
        ReportName.IncomeStatement => "綜合損益表",
        ReportName.GeneralLedger => "總分類帳",
        ReportName.SubsidiaryLedger => "明細分類帳",
        ReportName.ArAging => "應收帳款帳齡分析表",
        _ => name.ToString(),
    };

    // ---------- dates ----------

    public static string Roc(DateOnly d) => $"{d.Year - 1911:000}/{d.Month:00}/{d.Day:00}";

    private static string RocLong(DateOnly d) => $"{d.Year - 1911} 年 {d.Month} 月 {d.Day} 日";

    public static string RangeText(DateOnly from, DateOnly to) => $"中華民國 {RocLong(from)}至 {RocLong(to)}";

    public static string DateText(DateOnly date) => $"中華民國 {RocLong(date)}";

    /// <summary>The dates of the comparison column, or null without one.</summary>
    public static (DateOnly From, DateOnly To)? CompareRange(DateOnly from, DateOnly to, CompareMode mode)
    {
        switch (mode)
        {
            case CompareMode.PreviousYear:
                return (from.AddYears(-1), to.AddYears(-1));
            case CompareMode.PreviousPeriod:
                var prevTo = from.AddDays(-1);
                // Whole months move by whole months (11/01–11/30 → 10/01–10/31); other ranges by days.
                if (from.Day == 1 && to.AddDays(1).Day == 1)
                {
                    var months = (to.Year * 12 + to.Month) - (from.Year * 12 + from.Month) + 1;
                    return (from.AddMonths(-months), prevTo);
                }
                return (prevTo.AddDays(-(to.DayNumber - from.DayNumber)), prevTo);
            default:
                return null;
        }
    }

    // ---------- chart helpers ----------

    private sealed class Chart
    {
        private readonly Dictionary<Guid, ReportAccount> _byId;

        public Chart(IEnumerable<ReportAccount> accounts)
        {
            _byId = accounts.ToDictionary(a => a.Id);
            Postable = _byId.Values.Where(a => a.IsPostable).OrderBy(a => a.Code, StringComparer.Ordinal).ToList();
        }

        public IReadOnlyList<ReportAccount> Postable { get; }

        public ReportAccount? Get(Guid id) => _byId.GetValueOrDefault(id);

        public ReportAccount Root(ReportAccount a)
        {
            var seen = 0;
            while (a.ParentId is { } p && _byId.TryGetValue(p, out var parent) && seen++ < 32) a = parent;
            return a;
        }

        /// <summary>The account itself if postable, else its postable descendants.</summary>
        public IReadOnlyList<ReportAccount> PostableUnder(Guid id) =>
            Postable.Where(a => a.Id == id || IsDescendant(a, id)).ToList();

        private bool IsDescendant(ReportAccount a, Guid ancestor)
        {
            var seen = 0;
            while (a.ParentId is { } p && seen++ < 32)
            {
                if (p == ancestor) return true;
                if (!_byId.TryGetValue(p, out a!)) return false;
            }
            return false;
        }
    }

    private static string Label(ReportAccount a) => $"{a.Code} {a.Name}";

    private static bool IsCredit(AccountCategory c) => c is AccountCategory.Liability or AccountCategory.Equity or AccountCategory.Revenue;

    /// <summary>Amount in the category's direction: debit − credit for assets and expenses, credit − debit otherwise.</summary>
    private static decimal Signed(AccountCategory c, decimal debit, decimal credit) => IsCredit(c) ? credit - debit : debit - credit;

    private static ReportCell Money(decimal amount) => ReportCell.Money(amount);

    private static ReportCell MoneyOrEmpty(decimal amount) => amount == 0 ? ReportCell.Empty : Money(amount);

    private static ReportCell Pct(decimal part, decimal whole) => RoundingRules.Percent(part, whole) is { } p ? new ReportCell(Amount: p + 0.00m) : ReportCell.Empty;

    private static ReportCell Text(string? text) => ReportCell.Of(text);

    // ---------- 試算表 ----------

    public static ReportDocument TrialBalance(string company, IEnumerable<ReportAccount> accounts, IReadOnlyList<LedgerLine> lines, ReportOptions o)
    {
        var chart = new Chart(accounts);
        var byAccount = lines.Where(l => l.Date <= o.To).ToLookup(l => l.AccountId);
        var rows = new List<ReportRow>();
        var t = new decimal[6];
        foreach (var a in chart.Postable)
        {
            var own = byAccount[a.Id];
            var open = own.Where(l => l.Date < o.From).Sum(l => l.Debit - l.Credit);
            var debit = own.Where(l => l.Date >= o.From).Sum(l => l.Debit);
            var credit = own.Where(l => l.Date >= o.From).Sum(l => l.Credit);
            var close = open + debit - credit;
            if (!o.IncludeZero && open == 0 && debit == 0 && credit == 0) continue;
            var v = new[] { Math.Max(open, 0), Math.Max(-open, 0), debit, credit, Math.Max(close, 0), Math.Max(-close, 0) };
            for (var i = 0; i < 6; i++) t[i] += v[i];
            rows.Add(new ReportRow([Text(a.Code), Text(a.Name), .. v.Select(MoneyOrEmpty)], AccountId: a.Id));
        }
        rows.Add(new ReportRow([Text(""), Text("合計"), .. t.Select(Money)], RowStyle.Total));
        return new ReportDocument(ReportName.TrialBalance, Title(ReportName.TrialBalance), company, RangeText(o.From, o.To), o.From, o.To,
        [
            new("code", "代號", ColumnKind.Text), new("name", "會計科目", ColumnKind.Text),
            new("openDebit", "期初借餘", ColumnKind.Amount), new("openCredit", "期初貸餘", ColumnKind.Amount),
            new("debit", "本期借方", ColumnKind.Amount), new("credit", "本期貸方", ColumnKind.Amount),
            new("closeDebit", "期末借餘", ColumnKind.Amount), new("closeCredit", "期末貸餘", ColumnKind.Amount),
        ], rows, Balanced: t[0] == t[1] && t[2] == t[3] && t[4] == t[5], Landscape: true);
    }

    // ---------- 綜合損益表 ----------

    private sealed record Section(string RootCode, string Title, string TotalTitle, int Sign);

    // Sign: +1 adds to profit, −1 subtracts.
    private static readonly Section[] IncomeSections =
    [
        new("4", "營業收入", "營業收入合計", +1),
        new("5", "營業成本", "營業成本合計", -1),
        new("6", "營業費用", "營業費用合計", -1),
        new("71", "營業外收益", "營業外收益合計", +1),
        new("75", "營業外費損", "營業外費損合計", -1),
        new("81", "所得稅費用", "所得稅費用合計", -1),
    ];

    private static string IncomeSectionOf(Chart chart, ReportAccount a)
    {
        var root = chart.Root(a).Code;
        if (IncomeSections.Any(s => s.RootCode == root)) return root;
        return a.Category == AccountCategory.Revenue ? "71" : "75";
    }

    public static ReportDocument IncomeStatement(string company, IEnumerable<ReportAccount> accounts, IReadOnlyList<LedgerLine> lines, ReportOptions o)
    {
        var chart = new Chart(accounts);
        var compare = CompareRange(o.From, o.To, o.Compare);
        var pl = lines.Where(l => l.EntryType != EntryType.Closing).ToLookup(l => l.AccountId);

        decimal Amount(ReportAccount a, DateOnly from, DateOnly to) =>
            pl[a.Id].Where(l => l.Date >= from && l.Date <= to).Sum(l => Signed(a.Category, l.Debit, l.Credit));

        var accountsBySection = chart.Postable.Where(a => a.Category is AccountCategory.Revenue or AccountCategory.Expense)
            .GroupBy(a => IncomeSectionOf(chart, a)).ToDictionary(g => g.Key, g => g.ToList());
        var totals = new Dictionary<string, (decimal Cur, decimal Cmp)>();
        foreach (var s in IncomeSections)
        {
            var list = accountsBySection.GetValueOrDefault(s.RootCode) ?? [];
            totals[s.RootCode] = (list.Sum(a => Amount(a, o.From, o.To)), compare is { } c ? list.Sum(a => Amount(a, c.From, c.To)) : 0);
        }
        var revenue = totals["4"];

        var rows = new List<ReportRow>();
        List<ReportCell> Cells(string code, string name, decimal cur, decimal cmp)
        {
            var cells = new List<ReportCell> { Text(code), Text(name), Money(cur), Pct(cur, revenue.Cur) };
            if (compare is not null) cells.AddRange([Money(cmp), Pct(cmp, revenue.Cmp)]);
            return cells;
        }
        List<ReportCell> Heading(string name) => [Text(""), Text(name), .. Enumerable.Repeat(ReportCell.Empty, compare is null ? 2 : 4)];

        var running = (Cur: 0m, Cmp: 0m);
        void Computed(string name)
        {
            rows.Add(new ReportRow(Cells("", name, running.Cur, running.Cmp), RowStyle.Total));
        }
        foreach (var s in IncomeSections)
        {
            var list = accountsBySection.GetValueOrDefault(s.RootCode) ?? [];
            var (cur, cmp) = totals[s.RootCode];
            var shown = list.Select(a => (a, Cur: Amount(a, o.From, o.To), Cmp: compare is { } c ? Amount(a, c.From, c.To) : 0))
                .Where(x => o.IncludeZero || x.Cur != 0 || x.Cmp != 0).ToList();
            if (shown.Count > 0 || s.RootCode is "4" or "5" or "6")
            {
                rows.Add(new ReportRow(Heading(s.Title), RowStyle.Section));
                foreach (var (a, ac, am) in shown)
                    rows.Add(new ReportRow(Cells(a.Code, a.Name, ac, am), Level: 1, AccountId: a.Id));
                rows.Add(new ReportRow(Cells("", s.TotalTitle, cur, cmp), RowStyle.Subtotal));
            }
            running = (running.Cur + s.Sign * cur, running.Cmp + s.Sign * cmp);
            switch (s.RootCode)
            {
                case "5": Computed("營業毛利（毛損）"); break;
                case "6": Computed("營業淨利（淨損）"); break;
                case "75": Computed("稅前淨利（淨損）"); break;
                case "81": Computed("本期淨利（淨損）"); break;
            }
        }

        var columns = new List<ReportColumn>
        {
            new("code", "代號", ColumnKind.Text), new("name", "項目", ColumnKind.Text),
            new("amount", $"{Roc(o.From)}–{Roc(o.To)}", ColumnKind.Amount), new("percent", "%", ColumnKind.Percent),
        };
        if (compare is { } cr)
            columns.AddRange([new("compareAmount", $"{Roc(cr.From)}–{Roc(cr.To)}", ColumnKind.Amount), new("comparePercent", "%", ColumnKind.Percent)]);
        return new ReportDocument(ReportName.IncomeStatement, Title(ReportName.IncomeStatement), company, RangeText(o.From, o.To), o.From, o.To,
            columns, rows);
    }

    // ---------- 資產負債表 ----------

    private static bool IsCurrent(ReportAccount a) =>
        a.Category == AccountCategory.Asset ? a.Code.StartsWith("11", StringComparison.Ordinal) || a.Code.StartsWith("12", StringComparison.Ordinal)
        : a.Code.StartsWith("21", StringComparison.Ordinal) || a.Code.StartsWith("22", StringComparison.Ordinal);

    public static ReportDocument BalanceSheet(string company, IEnumerable<ReportAccount> accounts, IReadOnlyList<LedgerLine> lines, ReportOptions o)
    {
        var chart = new Chart(accounts);
        var compareTo = o.Compare switch
        {
            CompareMode.PreviousYear => o.To.AddYears(-1),
            CompareMode.PreviousPeriod => o.From.AddDays(-1),
            _ => (DateOnly?)null,
        };
        var byAccount = lines.ToLookup(l => l.AccountId);
        decimal Balance(ReportAccount a, DateOnly asOf) => byAccount[a.Id].Where(l => l.Date <= asOf).Sum(l => Signed(a.Category, l.Debit, l.Credit));

        decimal Earnings(DateOnly asOf) => chart.Postable
            .Where(a => a.Category is AccountCategory.Revenue or AccountCategory.Expense)
            .Sum(a => a.Category == AccountCategory.Revenue ? Balance(a, asOf) : -Balance(a, asOf));

        List<(ReportAccount A, decimal Cur, decimal Cmp)> Of(Func<ReportAccount, bool> filter) =>
            chart.Postable.Where(filter)
                .Select(a => (a, Balance(a, o.To), compareTo is { } d ? Balance(a, d) : 0m))
                .Where(x => o.IncludeZero || x.Item2 != 0 || x.Item3 != 0).ToList();

        var currentAssets = Of(a => a.Category == AccountCategory.Asset && IsCurrent(a));
        var otherAssets = Of(a => a.Category == AccountCategory.Asset && !IsCurrent(a));
        var currentLiab = Of(a => a.Category == AccountCategory.Liability && IsCurrent(a));
        var otherLiab = Of(a => a.Category == AccountCategory.Liability && !IsCurrent(a));
        var equity = Of(a => a.Category == AccountCategory.Equity);
        // Totals use every account, shown or not.
        (decimal Cur, decimal Cmp) Sum(AccountCategory c) => (
            chart.Postable.Where(a => a.Category == c).Sum(a => Balance(a, o.To)),
            compareTo is { } d ? chart.Postable.Where(a => a.Category == c).Sum(a => Balance(a, d)) : 0);
        var assets = Sum(AccountCategory.Asset);
        var liabilities = Sum(AccountCategory.Liability);
        var earnings = (Cur: Earnings(o.To), Cmp: compareTo is { } e ? Earnings(e) : 0);
        var equityTotal = Sum(AccountCategory.Equity);
        equityTotal = (equityTotal.Cur + earnings.Cur, equityTotal.Cmp + earnings.Cmp);

        var rows = new List<ReportRow>();
        List<ReportCell> Cells(string code, string name, decimal cur, decimal cmp)
        {
            var cells = new List<ReportCell> { Text(code), Text(name), Money(cur), Pct(cur, assets.Cur) };
            if (compareTo is not null) cells.AddRange([Money(cmp), Pct(cmp, assets.Cmp)]);
            return cells;
        }
        List<ReportCell> Heading(string name) => [Text(""), Text(name), .. Enumerable.Repeat(ReportCell.Empty, compareTo is null ? 2 : 4)];
        void Group(string title, string totalTitle, List<(ReportAccount A, decimal Cur, decimal Cmp)> list, int level)
        {
            if (list.Count == 0) return;
            rows.Add(new ReportRow(Heading(title), RowStyle.Section, level));
            foreach (var (a, cur, cmp) in list) rows.Add(new ReportRow(Cells(a.Code, a.Name, cur, cmp), Level: level + 1, AccountId: a.Id));
            rows.Add(new ReportRow(Cells("", totalTitle, list.Sum(x => x.Cur), list.Sum(x => x.Cmp)), RowStyle.Subtotal, level));
        }

        rows.Add(new ReportRow(Heading("資產"), RowStyle.Section));
        Group("流動資產", "流動資產合計", currentAssets, 1);
        Group("非流動資產", "非流動資產合計", otherAssets, 1);
        rows.Add(new ReportRow(Cells("", "資產總計", assets.Cur, assets.Cmp), RowStyle.Total));
        rows.Add(new ReportRow(Heading("負債"), RowStyle.Section));
        Group("流動負債", "流動負債合計", currentLiab, 1);
        Group("非流動負債", "非流動負債合計", otherLiab, 1);
        rows.Add(new ReportRow(Cells("", "負債總計", liabilities.Cur, liabilities.Cmp), RowStyle.Total));
        rows.Add(new ReportRow(Heading("權益"), RowStyle.Section));
        foreach (var (a, cur, cmp) in equity) rows.Add(new ReportRow(Cells(a.Code, a.Name, cur, cmp), Level: 1, AccountId: a.Id));
        rows.Add(new ReportRow(Cells("", "本期損益", earnings.Cur, earnings.Cmp), Level: 1));
        rows.Add(new ReportRow(Cells("", "權益總計", equityTotal.Cur, equityTotal.Cmp), RowStyle.Total));
        rows.Add(new ReportRow(Cells("", "負債及權益總計", liabilities.Cur + equityTotal.Cur, liabilities.Cmp + equityTotal.Cmp), RowStyle.Total));

        var columns = new List<ReportColumn>
        {
            new("code", "代號", ColumnKind.Text), new("name", "項目", ColumnKind.Text),
            new("amount", Roc(o.To), ColumnKind.Amount), new("percent", "%", ColumnKind.Percent),
        };
        if (compareTo is { } ct) columns.AddRange([new("compareAmount", Roc(ct), ColumnKind.Amount), new("comparePercent", "%", ColumnKind.Percent)]);
        var balanced = assets.Cur == liabilities.Cur + equityTotal.Cur && assets.Cmp == liabilities.Cmp + equityTotal.Cmp;
        return new ReportDocument(ReportName.BalanceSheet, Title(ReportName.BalanceSheet), company, DateText(o.To), o.From, o.To,
            columns, rows, Balanced: balanced);
    }

    // ---------- 總分類帳／明細分類帳 ----------

    private static (string Side, decimal Amount) SideOf(decimal debitMinusCredit) =>
        debitMinusCredit > 0 ? ("借", debitMinusCredit) : debitMinusCredit < 0 ? ("貸", -debitMinusCredit) : ("平", 0m);

    private static IReadOnlyList<ReportAccount> LedgerAccounts(Chart chart, ReportOptions o) =>
        o.AccountId is { } id ? chart.PostableUnder(id) : chart.Postable;

    public static ReportDocument GeneralLedger(string company, IEnumerable<ReportAccount> accounts, IReadOnlyList<LedgerLine> lines, ReportOptions o)
    {
        var chart = new Chart(accounts);
        var byAccount = lines.Where(l => l.Date <= o.To && (o.PartnerId is null || l.PartnerId == o.PartnerId)).ToLookup(l => l.AccountId);
        var rows = new List<ReportRow>();
        foreach (var a in LedgerAccounts(chart, o))
        {
            var own = byAccount[a.Id].ToList();
            var balance = own.Where(l => l.Date < o.From).Sum(l => l.Debit - l.Credit);
            var period = own.Where(l => l.Date >= o.From).ToList();
            if (!o.IncludeZero && balance == 0 && period.Count == 0) continue;
            rows.Add(new ReportRow([Text(Label(a)), .. Enumerable.Repeat(ReportCell.Empty, 5)], RowStyle.Section, AccountId: a.Id));
            var (s0, b0) = SideOf(balance);
            rows.Add(new ReportRow([Text(Roc(o.From)), Text("期初餘額"), ReportCell.Empty, ReportCell.Empty, Text(s0), Money(b0)], Level: 1));
            foreach (var month in period.GroupBy(l => new YearMonth(l.Date.Year, l.Date.Month)).OrderBy(g => g.Key))
            {
                var debit = month.Sum(l => l.Debit);
                var credit = month.Sum(l => l.Credit);
                balance += debit - credit;
                var (s, b) = SideOf(balance);
                var first = month.Key.FirstDay < o.From ? o.From : month.Key.FirstDay;
                var last = month.Key.LastDay > o.To ? o.To : month.Key.LastDay;
                rows.Add(new ReportRow([Text(month.Key.Roc), Text("本月合計"), Money(debit), Money(credit), Text(s), Money(b)],
                    Level: 1, AccountId: a.Id, DrillFrom: first, DrillTo: last));
            }
            var (se, be) = SideOf(balance);
            rows.Add(new ReportRow([Text(Roc(o.To)), Text("本期合計"), Money(period.Sum(l => l.Debit)), Money(period.Sum(l => l.Credit)), Text(se), Money(be)],
                RowStyle.Subtotal, 1, AccountId: a.Id));
        }
        return new ReportDocument(ReportName.GeneralLedger, Title(ReportName.GeneralLedger), company, RangeText(o.From, o.To), o.From, o.To,
        [
            new("date", "日期／月份", ColumnKind.Text), new("memo", "摘要", ColumnKind.Text),
            new("debit", "借方", ColumnKind.Amount), new("credit", "貸方", ColumnKind.Amount),
            new("side", "借或貸", ColumnKind.Text), new("balance", "餘額", ColumnKind.Amount),
        ], rows);
    }

    public static ReportDocument SubsidiaryLedger(string company, IEnumerable<ReportAccount> accounts, IReadOnlyList<LedgerLine> lines, ReportOptions o)
    {
        var chart = new Chart(accounts);
        var byAccount = lines.Where(l => l.Date <= o.To && (o.PartnerId is null || l.PartnerId == o.PartnerId)).ToLookup(l => l.AccountId);
        var rows = new List<ReportRow>();
        foreach (var a in LedgerAccounts(chart, o))
        {
            var own = byAccount[a.Id].ToList();
            var balance = own.Where(l => l.Date < o.From).Sum(l => l.Debit - l.Credit);
            var period = own.Where(l => l.Date >= o.From)
                .OrderBy(l => l.Date).ThenBy(l => l.EntryNo, StringComparer.Ordinal).ThenBy(l => l.LineNo).ToList();
            if (!o.IncludeZero && balance == 0 && period.Count == 0) continue;
            rows.Add(new ReportRow([Text(Label(a)), .. Enumerable.Repeat(ReportCell.Empty, 6)], RowStyle.Section, AccountId: a.Id));
            var (s0, b0) = SideOf(balance);
            rows.Add(new ReportRow([Text(Roc(o.From)), Text(""), Text("期初餘額"), ReportCell.Empty, ReportCell.Empty, Text(s0), Money(b0)], Level: 1));
            foreach (var l in period)
            {
                balance += l.Debit - l.Credit;
                var (s, b) = SideOf(balance);
                var memo = string.IsNullOrWhiteSpace(l.Memo) ? l.EntryMemo : l.Memo;
                rows.Add(new ReportRow([Text(Roc(l.Date)), Text(l.EntryNo), Text(memo), MoneyOrEmpty(l.Debit), MoneyOrEmpty(l.Credit), Text(s), Money(b)],
                    Level: 1, EntryId: l.EntryId));
            }
            var (se, be) = SideOf(balance);
            rows.Add(new ReportRow([Text(Roc(o.To)), Text(""), Text("本期合計"), Money(period.Sum(l => l.Debit)), Money(period.Sum(l => l.Credit)), Text(se), Money(be)],
                RowStyle.Subtotal, 1));
        }
        return new ReportDocument(ReportName.SubsidiaryLedger, Title(ReportName.SubsidiaryLedger), company, RangeText(o.From, o.To), o.From, o.To,
        [
            new("date", "日期", ColumnKind.Text), new("entryNo", "傳票號碼", ColumnKind.Text), new("memo", "摘要", ColumnKind.Text),
            new("debit", "借方", ColumnKind.Amount), new("credit", "貸方", ColumnKind.Amount),
            new("side", "借或貸", ColumnKind.Text), new("balance", "餘額", ColumnKind.Amount),
        ], rows, Landscape: true);
    }

    // ---------- 應收帳款帳齡 ----------

    public static ReportDocument ArAging(string company, DateOnly asOf, IReadOnlyList<AgingInputRow> input)
    {
        var rows = new List<ReportRow>();
        var totals = new decimal[5];
        foreach (var r in input.Where(r => r.Buckets.Sum() != 0).OrderByDescending(r => r.Buckets.Sum()).ThenBy(r => r.PartnerName, StringComparer.Ordinal))
        {
            for (var i = 0; i < 5; i++) totals[i] += r.Buckets[i];
            rows.Add(new ReportRow([Text(r.PartnerName), Text($"{r.PaymentTermsDays} 天"), .. r.Buckets.Select(MoneyOrEmpty), Money(r.Buckets.Sum())],
                PartnerId: r.PartnerId));
        }
        rows.Add(new ReportRow([Text("合計"), Text(""), .. totals.Select(Money), Money(totals.Sum())], RowStyle.Total));
        return new ReportDocument(ReportName.ArAging, Title(ReportName.ArAging), company, DateText(asOf), asOf, asOf,
        [
            new("partner", "客戶", ColumnKind.Text), new("terms", "收款天數", ColumnKind.Text),
            new("current", "未到期", ColumnKind.Amount), new("days1To30", "逾期 1–30 天", ColumnKind.Amount),
            new("days31To60", "31–60 天", ColumnKind.Amount), new("days61To90", "61–90 天", ColumnKind.Amount),
            new("over90", "超過 90 天", ColumnKind.Amount), new("total", "合計", ColumnKind.Amount),
        ], rows, Landscape: true);
    }
}
