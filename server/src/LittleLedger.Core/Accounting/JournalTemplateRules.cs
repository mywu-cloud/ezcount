namespace LittleLedger.Core.Accounting;

/// <summary>One line of a 常用分錄範本: amounts are optional (a template may only fix accounts).</summary>
public sealed record TemplateLineInput(Guid AccountId, decimal Debit, decimal Credit, string? Memo);

/// <summary>
/// 常用分錄範本 (05-ui-spec.md 傳票輸入). A template is not a journal entry: it never posts and
/// never counts toward the trial, so lines may leave both amounts empty. Applying a template only
/// fills the entry form; the entry itself still goes through <see cref="JournalEngine"/>.
/// </summary>
public static class JournalTemplateRules
{
    public const int MaxNameLength = 40;
    public const int MaxLines = 50;
    public const int MaxTemplates = 200;

    public static void Validate(string name, EntryType type, IReadOnlyList<TemplateLineInput> lines, IReadOnlyDictionary<Guid, IAccountInfo> accounts)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw Invalid("請輸入範本名稱", "範本名稱不可空白，例如「每月房租」。");
        if (name.Length > MaxNameLength)
            throw Invalid("範本名稱過長", $"範本名稱最多 {MaxNameLength} 個字，目前有 {name.Length} 個字。");
        JournalEngine.EnsureManualType(type);
        if (lines.Count == 0)
            throw Invalid("範本沒有分錄", "範本至少要有 1 列分錄。");
        if (lines.Count > MaxLines)
            throw Invalid("範本分錄過多", $"範本最多 {MaxLines} 列分錄。");

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var n = i + 1;
            if (line.Debit < 0 || line.Credit < 0)
                throw Invalid("金額不可為負數", $"第 {n} 列的金額是負數，請改成正數並放在借方或貸方。");
            if (line.Debit != 0 && line.Credit != 0)
                throw Invalid("每列只能填借方或貸方", $"第 {n} 列同時有借方與貸方金額，請只保留一邊。");
            if (!RoundingRules.IsMoney(line.Debit) || !RoundingRules.IsMoney(line.Credit))
                throw Invalid("金額小數位數過多", $"第 {n} 列的金額最多到小數點後 2 位。");
            if (line.Debit > JournalEngine.MaxLineAmount || line.Credit > JournalEngine.MaxLineAmount)
                throw Invalid("金額過大", $"第 {n} 列的金額超過系統上限。");
            if (line.Memo is { Length: > JournalEngine.MaxMemoLength })
                throw Invalid("摘要過長", $"第 {n} 列的摘要最多 {JournalEngine.MaxMemoLength} 個字。");
            if (!accounts.TryGetValue(line.AccountId, out var account))
                throw new AccountingRuleException("ACCOUNT_NOT_FOUND", "找不到科目", $"第 {n} 列的科目不存在，請重新選擇。");
            try
            {
                AccountRules.EnsurePostable(account);
            }
            catch (AccountingRuleException e)
            {
                throw new AccountingRuleException(e.Code, e.Title, $"第 {n} 列：{e.Message}");
            }
        }
    }

    private static AccountingRuleException Invalid(string title, string message) =>
        new("INVALID_TEMPLATE", title, message);
}
