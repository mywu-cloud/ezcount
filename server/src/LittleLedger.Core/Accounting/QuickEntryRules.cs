using System.Text.RegularExpressions;

namespace LittleLedger.Core.Accounting;

public enum QuickEntryKind
{
    Income,
    Expense,
    Transfer,
}

public enum PaymentMethod
{
    Cash,
    Bank,
    CreditCard,
}

/// <summary>A category button of the 簡易記帳卡片, mapped to an account by name (06-taiwan-compliance.md).</summary>
public sealed record QuickEntryCategory(string Code, QuickEntryKind Kind, string Label, string AccountName);

/// <summary>The two accounts of the generated entry, by name; resolved against the chart by the caller.</summary>
public sealed record QuickEntryPosting(string DebitAccountName, string CreditAccountName, EntryType EntryType);

/// <summary>
/// 簡易記帳 (B3): one amount, one category, one payment method → a two-line journal entry that
/// still goes through <see cref="JournalEngine"/>. The mapping is the table in
/// 06-taiwan-compliance.md「預設會計科目表」.
/// </summary>
public static partial class QuickEntryRules
{
    public const int MaxCounterpartyLength = 60;
    public const int MaxNoteLength = 200;

    public static readonly IReadOnlyList<QuickEntryCategory> Categories =
    [
        new("purchase", QuickEntryKind.Expense, "進貨", "進貨"),
        new("rent", QuickEntryKind.Expense, "店面租金", "租金支出"),
        new("utilities", QuickEntryKind.Expense, "水電瓦斯", "水電瓦斯費"),
        new("salary", QuickEntryKind.Expense, "薪資", "薪資支出"),
        new("freight", QuickEntryKind.Expense, "運費", "運費"),
        new("travel", QuickEntryKind.Expense, "交通", "旅費"),
        new("entertainment", QuickEntryKind.Expense, "餐敘", "交際費"),
        new("stationery", QuickEntryKind.Expense, "文具用品", "文具用品"),
        new("telecom", QuickEntryKind.Expense, "電話網路", "郵電費"),
        new("other_expense", QuickEntryKind.Expense, "其他", "其他費用"),
        new("sales", QuickEntryKind.Income, "銷貨收入", "銷貨收入"),
        new("service", QuickEntryKind.Income, "勞務收入", "勞務收入"),
        new("interest", QuickEntryKind.Income, "利息收入", "利息收入"),
        new("other_income", QuickEntryKind.Income, "其他收入", "其他收入"),
    ];

    public static string MethodLabel(PaymentMethod method) => method switch
    {
        PaymentMethod.Cash => "現金",
        PaymentMethod.Bank => "銀行存款",
        _ => "信用卡",
    };

    /// <summary>
    /// The money account for a payment method. A credit card is a payable when paying and a
    /// receivable when a customer pays by card (信用卡收款改借應收帳款); in a transfer it is the
    /// card payable being paid off.
    /// </summary>
    public static string PaymentAccountName(PaymentMethod method, QuickEntryKind kind) => method switch
    {
        PaymentMethod.Cash => "現金",
        PaymentMethod.Bank => "銀行存款",
        _ => kind == QuickEntryKind.Income ? "應收帳款－信用卡" : "應付帳款－信用卡",
    };

    public static QuickEntryCategory? FindCategory(string? code) => Categories.FirstOrDefault(c => c.Code == code);

    /// <summary>
    /// 支出＝借類別、貸付款；收入＝借收款、貸類別；轉帳＝借轉入、貸轉出.
    /// </summary>
    public static QuickEntryPosting Plan(QuickEntryKind kind, string? categoryCode, PaymentMethod method, PaymentMethod? toMethod)
    {
        switch (kind)
        {
            case QuickEntryKind.Transfer:
                if (toMethod is null)
                    throw Invalid("請選擇轉入的帳戶", "轉帳要選擇從哪裡轉出、轉入哪裡，例如「現金 → 銀行存款」。");
                if (toMethod == method)
                    throw Invalid("轉出與轉入相同", "轉帳的轉出與轉入不能是同一個帳戶，請重新選擇。");
                if (method == PaymentMethod.CreditCard)
                    throw Invalid("信用卡不能轉出", "信用卡不能當作轉出帳戶；刷卡付款請改用「支出」。繳信用卡費請選「銀行存款 → 信用卡」或「現金 → 信用卡」。");
                return new(PaymentAccountName(toMethod.Value, kind), PaymentAccountName(method, kind), EntryType.Transfer);
            default:
                var category = FindCategory(categoryCode);
                if (category is null || category.Kind != kind)
                    throw Invalid("請選擇類別", kind == QuickEntryKind.Expense ? "請選擇這筆支出的類別，例如「店面租金」。" : "請選擇這筆收入的類別，例如「銷貨收入」。");
                var money = PaymentAccountName(method, kind);
                return kind == QuickEntryKind.Expense
                    ? new(category.AccountName, money, EntryType.Payment)
                    : new(money, category.AccountName, EntryType.Receipt);
        }
    }

    /// <summary>Positive, at most 2 decimals, within the line limit.</summary>
    public static void ValidateAmount(decimal amount)
    {
        if (amount <= 0) throw Invalid("請輸入金額", "金額必須大於 0。");
        if (!RoundingRules.IsMoney(amount)) throw Invalid("金額小數位數過多", "金額最多到小數點後 2 位。");
        if (amount > JournalEngine.MaxLineAmount) throw Invalid("金額過大", "金額超過系統上限，請確認是否多打了位數。");
    }

    /// <summary>統一發票號碼：2 個大寫英文字母＋8 位數字，例如 AB12345678.</summary>
    public static string? NormalizeInvoiceNo(bool hasInvoice, string? invoiceNo)
    {
        if (!hasInvoice) return null;
        var s = (invoiceNo ?? "").Trim().Replace("-", "").ToUpperInvariant();
        if (!InvoiceNoPattern().IsMatch(s))
            throw Invalid("發票號碼格式不正確", "發票號碼是 2 個英文字母加 8 位數字，例如 AB12345678。沒有發票請取消勾選「有發票」。");
        return s;
    }

    /// <summary>Document numbers: Q + YYYYMM + 4 digits by document date, e.g. Q2026120001.</summary>
    public static string NextDocNumber(DateOnly date, string? lastInMonth)
    {
        var prefix = DocNumberPrefix(date);
        var seq = 0;
        if (lastInMonth is not null)
        {
            if (!lastInMonth.StartsWith(prefix, StringComparison.Ordinal) || lastInMonth.Length != prefix.Length + 4 ||
                !int.TryParse(lastInMonth.AsSpan(prefix.Length), out seq))
                throw new ArgumentException($"'{lastInMonth}' is not a quick-entry number of {prefix}.", nameof(lastInMonth));
        }
        if (seq >= 9999) throw new AccountingRuleException("DOC_NUMBER_EXHAUSTED", "本月單號已用完", "這個月的簡易記帳已超過 9999 筆，請聯絡客服。", RuleViolationKind.Conflict);
        return $"{prefix}{seq + 1:0000}";
    }

    public static string DocNumberPrefix(DateOnly date) => $"Q{date.Year:0000}{date.Month:00}";

    /// <summary>Entry memo: 類別（對象）備註, trimmed to the memo limit.</summary>
    public static string EntryMemo(QuickEntryKind kind, string? categoryCode, PaymentMethod method, PaymentMethod? toMethod, string? counterparty, string? note)
    {
        var head = kind == QuickEntryKind.Transfer
            ? $"轉帳 {MethodLabel(method)}→{MethodLabel(toMethod ?? method)}"
            : FindCategory(categoryCode)?.Label ?? "";
        var text = head + (string.IsNullOrWhiteSpace(counterparty) ? "" : $"（{counterparty.Trim()}）") + (string.IsNullOrWhiteSpace(note) ? "" : $" {note.Trim()}");
        return text.Length <= JournalEngine.MaxMemoLength ? text : text[..JournalEngine.MaxMemoLength];
    }

    private static AccountingRuleException Invalid(string title, string message) => new("INVALID_QUICK_ENTRY", title, message);

    [GeneratedRegex("^[A-Z]{2}[0-9]{8}$")]
    private static partial Regex InvoiceNoPattern();
}
