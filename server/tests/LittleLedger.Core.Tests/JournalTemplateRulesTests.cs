using LittleLedger.Core.Accounting;

namespace LittleLedger.Core.Tests;

public class JournalTemplateRulesTests
{
    private sealed record Acct(string Code, string Name, bool IsPostable, bool IsActive) : IAccountInfo;

    private static readonly Guid Cash = Guid.NewGuid();
    private static readonly Guid Rent = Guid.NewGuid();
    private static readonly Guid Header = Guid.NewGuid();
    private static readonly Guid Inactive = Guid.NewGuid();

    private static readonly IReadOnlyDictionary<Guid, IAccountInfo> Accounts = new Dictionary<Guid, IAccountInfo>
    {
        [Cash] = new Acct("1111", "現金", true, true),
        [Rent] = new Acct("6252", "租金支出", true, true),
        [Header] = new Acct("11", "流動資產", false, true),
        [Inactive] = new Acct("1112", "零用金", true, false),
    };

    private static void Validate(params TemplateLineInput[] lines) =>
        JournalTemplateRules.Validate("每月房租", EntryType.Payment, lines, Accounts);

    private static string Fails(Action act) => Assert.Throws<AccountingRuleException>(act).Message;

    [Fact]
    public void Accepts_lines_without_amounts_and_unbalanced_amounts()
    {
        Validate(new TemplateLineInput(Rent, 0, 0, "房租"), new(Cash, 0, 0, null));
        Validate(new TemplateLineInput(Rent, 25000m, 0, null), new(Cash, 0, 0, null));
        Validate(new TemplateLineInput(Rent, 25000.5m, 0, null));
    }

    [Fact]
    public void Rejects_bad_names_and_types()
    {
        Assert.Contains("不可空白", Fails(() => JournalTemplateRules.Validate(" ", EntryType.Payment, [new(Rent, 0, 0, null)], Accounts)));
        Assert.Contains("最多 40 個字", Fails(() => JournalTemplateRules.Validate(new string('房', 41), EntryType.Payment, [new(Rent, 0, 0, null)], Accounts)));
        Assert.Equal("ENTRY_TYPE_SYSTEM_ONLY", Assert.Throws<AccountingRuleException>(() =>
            JournalTemplateRules.Validate("結轉", EntryType.Closing, [new(Rent, 0, 0, null)], Accounts)).Code);
    }

    [Fact]
    public void Rejects_bad_lines()
    {
        Assert.Contains("至少要有 1 列", Fails(() => Validate()));
        Assert.Contains("最多 50 列", Fails(() => Validate(Enumerable.Repeat(new TemplateLineInput(Rent, 0, 0, null), 51).ToArray())));
        Assert.Contains("第 1 列的金額是負數", Fails(() => Validate(new TemplateLineInput(Rent, -1m, 0, null))));
        Assert.Contains("同時有借方與貸方", Fails(() => Validate(new TemplateLineInput(Rent, 1m, 1m, null))));
        Assert.Contains("小數點後 2 位", Fails(() => Validate(new TemplateLineInput(Rent, 1.001m, 0, null))));
        Assert.Contains("超過系統上限", Fails(() => Validate(new TemplateLineInput(Rent, JournalEngine.MaxLineAmount + 1, 0, null))));
        Assert.Contains("摘要最多", Fails(() => Validate(new TemplateLineInput(Rent, 0, 0, new string('a', 201)))));
        Assert.Equal("ACCOUNT_NOT_FOUND", Assert.Throws<AccountingRuleException>(() => Validate(new TemplateLineInput(Guid.NewGuid(), 0, 0, null))).Code);
        Assert.StartsWith("第 2 列：", Fails(() => Validate(new TemplateLineInput(Rent, 0, 0, null), new(Header, 0, 0, null))));
        Assert.StartsWith("第 1 列：", Fails(() => Validate(new TemplateLineInput(Inactive, 0, 0, null))));
    }
}
