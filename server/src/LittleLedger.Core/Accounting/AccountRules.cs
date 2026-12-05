namespace LittleLedger.Core.Accounting;

public enum AccountCategory
{
    Asset,
    Liability,
    Equity,
    Revenue,
    Expense,
}

public enum Side
{
    Debit,
    Credit,
}

/// <summary>A broken accounting rule; the API maps it to 422 with a Chinese explanation.</summary>
public sealed class AccountingRuleException(string code, string title, string detail) : Exception(detail)
{
    public string Code { get; } = code;
    public string Title { get; } = title;
}

/// <summary>What the rules need to know about an account (an entity or a template line).</summary>
public interface IAccountInfo
{
    string Code { get; }
    string Name { get; }
    bool IsPostable { get; }
    bool IsActive { get; }
}

public static class AccountRules
{
    public const int MaxCodeLength = 10;
    public const int MaxNameLength = 50;

    /// <summary>Assets and expenses increase on the debit side; the rest on the credit side.</summary>
    public static Side NormalSideFor(AccountCategory category) =>
        category is AccountCategory.Asset or AccountCategory.Expense ? Side.Debit : Side.Credit;

    public static bool IsValidCode(string? code) =>
        code is { Length: >= 1 and <= MaxCodeLength } && code.All(char.IsAsciiDigit);

    /// <summary>
    /// Only active detail (明細) accounts may appear in journal lines. The journal engine
    /// (B1) calls this for every line inside its transaction.
    /// </summary>
    public static void EnsurePostable(IAccountInfo account)
    {
        if (!account.IsPostable)
            throw new AccountingRuleException("ACCOUNT_NOT_POSTABLE", "不能使用統制科目入帳",
                $"「{account.Code} {account.Name}」是統制科目，不能直接入帳。請改選它底下的明細科目。");
        if (!account.IsActive)
            throw new AccountingRuleException("ACCOUNT_INACTIVE", "科目已停用",
                $"「{account.Code} {account.Name}」已停用。請改選其他科目，或請有權限的人重新啟用。");
    }
}
