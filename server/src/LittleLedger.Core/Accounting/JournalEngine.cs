namespace LittleLedger.Core.Accounting;

public enum EntryType
{
    Receipt,
    Payment,
    Transfer,
    /// <summary>期初開帳 — does not count toward the trial limit.</summary>
    Opening,
    /// <summary>System-generated closing entries (B7) — cannot be entered by hand.</summary>
    Closing,
}

public enum EntryStatus
{
    Draft,
    Pending,
    Posted,
    Void,
}

public enum EntryAction
{
    Update,
    Delete,
    Submit,
    Return,
    Approve,
    Post,
    Void,
}

public sealed record JournalLineInput(
    Guid AccountId, decimal Debit, decimal Credit, string? Memo = null, Guid? DeptId = null, Guid? ProjectId = null, Guid? PartnerId = null);

public sealed record EntryTotals(decimal Debit, decimal Credit)
{
    public bool IsBalanced => Debit == Credit && Debit > 0;
    public decimal Difference => Debit - Credit;
}

/// <summary>
/// The accounting engine's rules (CLAUDE.md rule 2): every path that writes to the ledger goes
/// through these checks inside its database transaction. Pure functions, no database.
/// </summary>
public static class JournalEngine
{
    public const int MinLines = 2;
    public const int MaxLines = 500;
    public const int MaxMemoLength = 200;
    public const decimal MaxLineAmount = 9_999_999_999_999_999.99m; // NUMERIC(18,2)

    /// <summary>
    /// Line-level rules: one side only, positive, at most 2 decimals, active detail account.
    /// Balance is not required here: drafts may be saved unbalanced.
    /// </summary>
    public static void ValidateLines(IReadOnlyList<JournalLineInput> lines, IReadOnlyDictionary<Guid, IAccountInfo> accounts)
    {
        if (lines.Count < MinLines)
            throw Invalid("ENTRY_TOO_FEW_LINES", "分錄不足", $"一張傳票至少要有 {MinLines} 列分錄（至少一借一貸）。");
        if (lines.Count > MaxLines)
            throw Invalid("ENTRY_TOO_MANY_LINES", "分錄過多", $"一張傳票最多 {MaxLines} 列分錄，請拆成多張傳票。");

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var n = i + 1;
            if (line.Debit < 0 || line.Credit < 0)
                throw Invalid("INVALID_LINE", "金額不可為負數", $"第 {n} 列的金額是負數。要沖回請把金額放到另一邊（借改貸、貸改借）。");
            if ((line.Debit == 0) == (line.Credit == 0))
                throw Invalid("INVALID_LINE", "每列只能填借方或貸方", $"第 {n} 列必須只在借方或貸方其中一邊填金額，另一邊為 0。");
            if (!RoundingRules.IsMoney(line.Debit) || !RoundingRules.IsMoney(line.Credit))
                throw Invalid("INVALID_LINE", "金額小數位數過多", $"第 {n} 列的金額最多到小數點後 2 位。");
            if (line.Debit > MaxLineAmount || line.Credit > MaxLineAmount)
                throw Invalid("INVALID_LINE", "金額過大", $"第 {n} 列的金額超過系統上限。");
            if (line.Memo is { Length: > MaxMemoLength })
                throw Invalid("INVALID_LINE", "摘要過長", $"第 {n} 列的摘要最多 {MaxMemoLength} 個字。");
            if (!accounts.TryGetValue(line.AccountId, out var account))
                throw Invalid("ACCOUNT_NOT_FOUND", "找不到科目", $"第 {n} 列的科目不存在，請重新選擇。");
            try
            {
                AccountRules.EnsurePostable(account);
            }
            catch (AccountingRuleException e)
            {
                throw Invalid(e.Code, e.Title, $"第 {n} 列：{e.Message}");
            }
        }
    }

    public static EntryTotals Totals(IEnumerable<JournalLineInput> lines)
    {
        decimal debit = 0, credit = 0;
        foreach (var l in lines)
        {
            debit += l.Debit;
            credit += l.Credit;
        }
        return new EntryTotals(debit, credit);
    }

    /// <summary>Required before an entry can be submitted, approved or posted.</summary>
    public static EntryTotals EnsureBalanced(IReadOnlyList<JournalLineInput> lines)
    {
        var totals = Totals(lines);
        if (totals.Debit == 0 && totals.Credit == 0)
            throw Invalid("UNBALANCED_ENTRY", "傳票金額為 0", "傳票的借方與貸方合計都是 0，請輸入金額。");
        if (!totals.IsBalanced)
            throw Invalid("UNBALANCED_ENTRY", "借貸不平衡",
                $"借方合計 {RoundingRules.Display(totals.Debit)}，貸方合計 {RoundingRules.Display(totals.Credit)}，" +
                $"相差 {RoundingRules.Display(decimal.Abs(totals.Difference))}。請調整分錄使借貸相等。");
        return totals;
    }

    /// <summary>What may happen to an entry in each status.</summary>
    public static EntryStatus Transition(EntryStatus current, EntryAction action, bool approved = false) => (current, action) switch
    {
        (EntryStatus.Draft, EntryAction.Update) => EntryStatus.Draft,
        (EntryStatus.Draft, EntryAction.Delete) => EntryStatus.Draft,
        (EntryStatus.Draft, EntryAction.Submit) => EntryStatus.Pending,
        (EntryStatus.Pending, EntryAction.Return) => EntryStatus.Draft,
        (EntryStatus.Pending, EntryAction.Approve) when !approved => EntryStatus.Pending,
        (EntryStatus.Pending, EntryAction.Approve) => throw Conflict("ENTRY_ALREADY_APPROVED", "傳票已審核", "這張傳票已經審核過，請直接過帳。"),
        (EntryStatus.Pending, EntryAction.Post) when approved => EntryStatus.Posted,
        (EntryStatus.Pending, EntryAction.Post) => throw Conflict("ENTRY_NOT_APPROVED", "傳票尚未審核", "傳票要先經過審核才能過帳。"),
        (EntryStatus.Posted, EntryAction.Void) => EntryStatus.Void,
        _ => throw Conflict("ENTRY_STATUS_INVALID", "目前狀態不能執行這個動作", Explain(current, action)),
    };

    private static string Explain(EntryStatus current, EntryAction action) => (current, action) switch
    {
        (EntryStatus.Pending, EntryAction.Update or EntryAction.Delete) => "待審核的傳票不能修改或刪除，請先請審核者退回成草稿。",
        (EntryStatus.Posted, EntryAction.Update or EntryAction.Delete) => "已過帳的傳票不能修改或刪除。如有錯誤，請作廢後重開，或另開調整傳票更正。",
        (EntryStatus.Void, _) => "這張傳票已作廢，不能再做任何變更。",
        (EntryStatus.Draft, EntryAction.Void) => "草稿不需作廢，可以直接刪除。",
        (EntryStatus.Draft, _) => "草稿要先送審。",
        (EntryStatus.Posted, _) => "這張傳票已過帳。",
        _ => "請重新整理後再試。",
    };

    /// <summary>
    /// Entry numbers: year-month of the entry date + 4-digit sequence (2026120001), assigned
    /// when posting so posted entries are numbered without gaps (商業會計法 連續編號).
    /// </summary>
    public static string NextEntryNumber(DateOnly entryDate, string? lastNumberInMonth)
    {
        var prefix = $"{entryDate.Year:0000}{entryDate.Month:00}";
        var seq = 0;
        if (lastNumberInMonth is not null)
        {
            if (!lastNumberInMonth.StartsWith(prefix, StringComparison.Ordinal) || lastNumberInMonth.Length != prefix.Length + 4 ||
                !int.TryParse(lastNumberInMonth.AsSpan(prefix.Length), out seq))
                throw new ArgumentException($"'{lastNumberInMonth}' is not an entry number of {prefix}.", nameof(lastNumberInMonth));
        }
        if (seq >= 9999)
            throw Invalid("ENTRY_NUMBER_EXHAUSTED", "本月傳票編號已用完", "同一個月最多 9,999 張已過帳傳票。");
        return $"{prefix}{seq + 1:0000}";
    }

    public static string EntryNumberPrefix(DateOnly entryDate) => $"{entryDate.Year:0000}{entryDate.Month:00}";

    /// <summary>
    /// Dates must be on or after the company's start month (YYYY-MM) and in an open period.
    /// </summary>
    public static void EnsurePeriodOpen(DateOnly entryDate, string startPeriod, Func<int, int, bool> isClosed)
    {
        var start = DateOnly.ParseExact(startPeriod + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (entryDate < start)
            throw Invalid("BEFORE_START_PERIOD", "日期早於啟用月份",
                $"本帳套從 {start.Year - 1911}/{start.Month:00} 開始記帳，不能輸入更早的日期。啟用前的餘額請用期初開帳輸入。");
        if (isClosed(entryDate.Year, entryDate.Month))
            throw Conflict("PERIOD_CLOSED", "期間已關帳",
                $"{entryDate.Year - 1911}/{entryDate.Month:00} 已關帳，不能新增或修改這個月的傳票。如需更正，請在未關帳的月份開調整傳票，或請系統管理員反關帳。");
    }

    public static bool CountsTowardTrial(EntryType type) => type is not (EntryType.Opening or EntryType.Closing);

    public static void EnsureManualType(EntryType type)
    {
        if (type == EntryType.Closing)
            throw Invalid("ENTRY_TYPE_SYSTEM_ONLY", "結轉傳票由系統產生", "結轉傳票由月結、年結自動產生，不能手動建立。");
    }

    private static AccountingRuleException Invalid(string code, string title, string detail) => new(code, title, detail);

    private static AccountingRuleException Conflict(string code, string title, string detail) =>
        new(code, title, detail, RuleViolationKind.Conflict);
}
