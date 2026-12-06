using LittleLedger.Core.Accounting;

namespace LittleLedger.Core.Tests;

public class QuickEntryRulesTests
{
    [Fact]
    public void Expense_debits_the_category_and_credits_the_payment_account()
    {
        Assert.Equal(new QuickEntryPosting("租金支出", "銀行存款", EntryType.Payment),
            QuickEntryRules.Plan(QuickEntryKind.Expense, "rent", PaymentMethod.Bank, null));
        Assert.Equal(new QuickEntryPosting("郵電費", "應付帳款－信用卡", EntryType.Payment),
            QuickEntryRules.Plan(QuickEntryKind.Expense, "telecom", PaymentMethod.CreditCard, PaymentMethod.Cash));
    }

    [Fact]
    public void Income_debits_the_money_account_and_card_income_is_a_receivable()
    {
        Assert.Equal(new QuickEntryPosting("現金", "銷貨收入", EntryType.Receipt),
            QuickEntryRules.Plan(QuickEntryKind.Income, "sales", PaymentMethod.Cash, null));
        Assert.Equal(new QuickEntryPosting("應收帳款－信用卡", "勞務收入", EntryType.Receipt),
            QuickEntryRules.Plan(QuickEntryKind.Income, "service", PaymentMethod.CreditCard, null));
    }

    [Fact]
    public void Transfer_debits_the_destination_and_credits_the_source()
    {
        Assert.Equal(new QuickEntryPosting("銀行存款", "現金", EntryType.Transfer),
            QuickEntryRules.Plan(QuickEntryKind.Transfer, "rent", PaymentMethod.Cash, PaymentMethod.Bank));
        Assert.Equal(new QuickEntryPosting("應付帳款－信用卡", "銀行存款", EntryType.Transfer),
            QuickEntryRules.Plan(QuickEntryKind.Transfer, null, PaymentMethod.Bank, PaymentMethod.CreditCard));
    }

    [Theory]
    [InlineData(QuickEntryKind.Expense, null, PaymentMethod.Cash, null, "請選擇這筆支出的類別")]
    [InlineData(QuickEntryKind.Expense, "sales", PaymentMethod.Cash, null, "請選擇這筆支出的類別")]
    [InlineData(QuickEntryKind.Income, "rent", PaymentMethod.Cash, null, "請選擇這筆收入的類別")]
    [InlineData(QuickEntryKind.Transfer, null, PaymentMethod.Cash, null, "從哪裡轉出")]
    [InlineData(QuickEntryKind.Transfer, null, PaymentMethod.Bank, PaymentMethod.Bank, "不能是同一個帳戶")]
    [InlineData(QuickEntryKind.Transfer, null, PaymentMethod.CreditCard, PaymentMethod.Bank, "信用卡不能當作轉出帳戶")]
    public void Plan_rejects_incomplete_choices(QuickEntryKind kind, string? category, PaymentMethod method, PaymentMethod? to, string message)
    {
        var e = Assert.Throws<AccountingRuleException>(() => QuickEntryRules.Plan(kind, category, method, to));
        Assert.Equal("INVALID_QUICK_ENTRY", e.Code);
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Every_category_maps_to_an_account_of_both_chart_templates()
    {
        foreach (var template in new[] { ChartTemplate.Company, ChartTemplate.Freelancer })
        {
            var names = ChartTemplates.Get(template).Where(a => a.IsPostable).Select(a => a.Name).ToHashSet();
            foreach (var c in QuickEntryRules.Categories) Assert.Contains(c.AccountName, names);
            foreach (var m in Enum.GetValues<PaymentMethod>())
            {
                Assert.Contains(QuickEntryRules.PaymentAccountName(m, QuickEntryKind.Expense), names);
                Assert.Contains(QuickEntryRules.PaymentAccountName(m, QuickEntryKind.Income), names);
            }
        }
    }

    [Fact]
    public void Amounts_and_invoice_numbers_are_checked()
    {
        QuickEntryRules.ValidateAmount(0.01m);
        Assert.Contains("大於 0", Assert.Throws<AccountingRuleException>(() => QuickEntryRules.ValidateAmount(0m)).Message);
        Assert.Contains("小數點後 2 位", Assert.Throws<AccountingRuleException>(() => QuickEntryRules.ValidateAmount(1.001m)).Message);
        Assert.Contains("系統上限", Assert.Throws<AccountingRuleException>(() => QuickEntryRules.ValidateAmount(JournalEngine.MaxLineAmount + 1)).Message);

        Assert.Null(QuickEntryRules.NormalizeInvoiceNo(false, "garbage"));
        Assert.Equal("AB12345678", QuickEntryRules.NormalizeInvoiceNo(true, " ab-12345678 "));
        Assert.Contains("2 個英文字母加 8 位數字", Assert.Throws<AccountingRuleException>(() => QuickEntryRules.NormalizeInvoiceNo(true, "A123456789")).Message);
        Assert.Throws<AccountingRuleException>(() => QuickEntryRules.NormalizeInvoiceNo(true, null));
    }

    [Fact]
    public void Document_numbers_run_per_month()
    {
        var d = new DateOnly(2026, 12, 5);
        Assert.Equal("Q2026120001", QuickEntryRules.NextDocNumber(d, null));
        Assert.Equal("Q2026120010", QuickEntryRules.NextDocNumber(d, "Q2026120009"));
        Assert.Throws<ArgumentException>(() => QuickEntryRules.NextDocNumber(d, "Q2026110009"));
        Assert.Throws<ArgumentException>(() => QuickEntryRules.NextDocNumber(d, "Q20261200x9"));
        Assert.Equal("DOC_NUMBER_EXHAUSTED", Assert.Throws<AccountingRuleException>(() => QuickEntryRules.NextDocNumber(d, "Q2026129999")).Code);
    }

    [Fact]
    public void Entry_memo_names_the_category_counterparty_and_note()
    {
        Assert.Equal("店面租金（房東王先生） 12 月", QuickEntryRules.EntryMemo(QuickEntryKind.Expense, "rent", PaymentMethod.Bank, null, " 房東王先生 ", "12 月"));
        Assert.Equal("轉帳 現金→銀行存款", QuickEntryRules.EntryMemo(QuickEntryKind.Transfer, null, PaymentMethod.Cash, PaymentMethod.Bank, null, null));
        Assert.Equal(JournalEngine.MaxMemoLength, QuickEntryRules.EntryMemo(QuickEntryKind.Expense, "rent", PaymentMethod.Bank, null, null, new string('x', 300)).Length);
        Assert.Equal("信用卡", QuickEntryRules.MethodLabel(PaymentMethod.CreditCard));
    }
}
