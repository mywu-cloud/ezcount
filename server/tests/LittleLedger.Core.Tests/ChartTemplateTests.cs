using LittleLedger.Core.Accounting;

namespace LittleLedger.Core.Tests;

public class ChartTemplateTests
{
    public static TheoryData<ChartTemplate> Templates => new() { ChartTemplate.Company, ChartTemplate.Freelancer };

    /// <summary>Accounts that quick entry (06-taiwan-compliance.md 簡易記帳類別) maps to by name.</summary>
    private static readonly string[] QuickEntryAccounts =
    [
        "進貨", "租金支出", "水電瓦斯費", "薪資支出", "運費", "旅費", "交際費", "文具用品", "郵電費", "其他費用",
        "銷貨收入", "勞務收入", "利息收入", "其他收入", "現金", "銀行存款", "應付帳款－信用卡", "應收帳款",
    ];

    [Theory]
    [MemberData(nameof(Templates))]
    public void Template_is_a_consistent_tree(ChartTemplate template)
    {
        var accounts = ChartTemplates.Get(template);
        var byCode = accounts.ToDictionary(a => a.Code); // throws on duplicate codes
        // Quick entry maps categories to accounts by name, so detail names must be unique.
        var details = accounts.Where(a => a.IsPostable).ToList();
        Assert.Equal(details.Count, details.Select(a => a.Name).Distinct().Count());

        foreach (var a in accounts)
        {
            Assert.True(AccountRules.IsValidCode(a.Code), a.Code);
            Assert.True(a.Name.Length <= AccountRules.MaxNameLength);
            if (a.ParentCode is null) continue;
            var parent = byCode[a.ParentCode];
            Assert.False(parent.IsPostable, $"{a.Code}'s parent {parent.Code} must be a header");
            Assert.Equal(parent.Category, a.Category);
            Assert.StartsWith(a.ParentCode[..1], a.Code);
        }
        // Every header has at least one detail account under it.
        foreach (var header in accounts.Where(a => !a.IsPostable))
            Assert.Contains(accounts, a => a.ParentCode == header.Code);
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void Quick_entry_accounts_exist_as_detail_accounts(ChartTemplate template)
    {
        var postable = ChartTemplates.Get(template).Where(a => a.IsPostable).Select(a => a.Name).ToHashSet();
        foreach (var name in QuickEntryAccounts) Assert.Contains(name, postable);
    }

    [Fact]
    public void Company_template_has_about_150_accounts_and_the_freelancer_one_is_smaller()
    {
        var company = ChartTemplates.Get(ChartTemplate.Company);
        var freelancer = ChartTemplates.Get(ChartTemplate.Freelancer);
        Assert.InRange(company.Count(a => a.IsPostable), 120, 170);
        Assert.InRange(freelancer.Count(a => a.IsPostable), 40, 80);
        Assert.Equal(9, company.Count(a => a.ParentCode is null));
    }

    [Fact]
    public void Categories_and_contra_accounts()
    {
        var byCode = ChartTemplates.Get(ChartTemplate.Company).ToDictionary(a => a.Code);
        Assert.Equal((AccountCategory.Asset, Side.Debit), (byCode["1113"].Category, byCode["1113"].NormalSide));
        Assert.Equal((AccountCategory.Asset, Side.Credit), (byCode["1469"].Category, byCode["1469"].NormalSide)); // 累計折舊
        Assert.Equal((AccountCategory.Revenue, Side.Debit), (byCode["4171"].Category, byCode["4171"].NormalSide)); // 銷貨退回
        Assert.Equal((AccountCategory.Expense, Side.Credit), (byCode["5123"].Category, byCode["5123"].NormalSide)); // 進貨退出
        Assert.Equal((AccountCategory.Equity, Side.Debit), (byCode["3511"].Category, byCode["3511"].NormalSide)); // 庫藏股
        Assert.Equal(AccountCategory.Revenue, byCode["7481"].Category);
        Assert.Equal(AccountCategory.Expense, byCode["7881"].Category);
        Assert.Equal(Side.Credit, byCode["2182"].NormalSide);
        Assert.False(byCode["111"].IsPostable);
        Assert.Equal("111", byCode["1113"].ParentCode);
        Assert.Equal("ChartTemplate", typeof(ChartTemplate).Name);
        Assert.Equal("公司／商號", ChartTemplates.DisplayName(ChartTemplate.Company));
        Assert.Equal("自由工作者", ChartTemplates.DisplayName(ChartTemplate.Freelancer));
    }

    [Fact]
    public void Parser_rejects_malformed_text()
    {
        Assert.Throws<FormatException>(() => ChartTemplates.Parse("9 不存在"));
        Assert.Throws<FormatException>(() => ChartTemplates.Parse("1 資產\n    1111 現金"));
        Assert.Throws<FormatException>(() => ChartTemplates.Parse("1 資產\n  1111 現金 X"));
    }
}

public class AccountRulesTests
{
    private sealed record Acct(string Code, string Name, bool IsPostable, bool IsActive) : IAccountInfo;

    [Fact]
    public void Only_active_detail_accounts_are_postable()
    {
        AccountRules.EnsurePostable(new Acct("1113", "銀行存款", true, true));

        var header = Assert.Throws<AccountingRuleException>(() => AccountRules.EnsurePostable(new Acct("111", "現金及約當現金", false, true)));
        Assert.Equal("ACCOUNT_NOT_POSTABLE", header.Code);
        Assert.Contains("明細科目", header.Message);

        var inactive = Assert.Throws<AccountingRuleException>(() => AccountRules.EnsurePostable(new Acct("1112", "零用金", true, false)));
        Assert.Equal("ACCOUNT_INACTIVE", inactive.Code);
    }

    [Theory]
    [InlineData(AccountCategory.Asset, Side.Debit)]
    [InlineData(AccountCategory.Expense, Side.Debit)]
    [InlineData(AccountCategory.Liability, Side.Credit)]
    [InlineData(AccountCategory.Equity, Side.Credit)]
    [InlineData(AccountCategory.Revenue, Side.Credit)]
    public void Normal_side_by_category(AccountCategory category, Side side) =>
        Assert.Equal(side, AccountRules.NormalSideFor(category));

    [Theory]
    [InlineData("1113", true)]
    [InlineData("1", true)]
    [InlineData("1234567890", true)]
    [InlineData("12345678901", false)]
    [InlineData("11A3", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Code_format(string? code, bool valid) => Assert.Equal(valid, AccountRules.IsValidCode(code));
}
