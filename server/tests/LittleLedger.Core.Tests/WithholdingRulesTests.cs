using LittleLedger.Core.Accounting;
using LittleLedger.Core.TaxParams;
using LittleLedger.Core.Validation;
using LittleLedger.Core.Withholding;

namespace LittleLedger.Core.Tests;

/// <summary>B6 驗收: withholding and NHI supplement amounts from the legal parameters.</summary>
public class WithholdingRulesTests
{
    /// <summary>The built-in parameters in force on 2026-12-05 (115 年度).</summary>
    private static WithholdingParams Params2026()
    {
        var day = new DateOnly(2026, 12, 5);
        decimal P(string key) => BuiltInTaxParams.All.Single(p => p.Key == key && p.EffectiveFrom <= day && (p.EffectiveTo is null || p.EffectiveTo >= day)).AsDecimal();
        return new(P(TaxParamKeys.WithholdingSalaryRate), P(TaxParamKeys.WithholdingSalaryThreshold), P(TaxParamKeys.WithholdingOtherRate),
            P(TaxParamKeys.WithholdingSmallTaxExempt), P(TaxParamKeys.NhiSupplementRate), P(TaxParamKeys.NhiSupplementThreshold),
            P(TaxParamKeys.NhiSupplementCap), P(TaxParamKeys.MinWageMonthly));
    }

    private static readonly WithholdingParams P = Params2026();

    [Fact]
    public void Parameters_of_2026_are_the_published_ones()
    {
        Assert.Equal(new WithholdingParams(0.05m, 90501m, 0.10m, 2000m, 0.0211m, 20000m, 10000000m, 29500m), P);
    }

    [Theory]
    // 50 兼職或非每月薪資: 5% from the 起扣標準 90,501; NHI from the monthly minimum wage 29,500.
    [InlineData(IncomeType.SalaryNonFixed, 29499, 0, 0)]
    [InlineData(IncomeType.SalaryNonFixed, 29500, 0, 622)]
    [InlineData(IncomeType.SalaryNonFixed, 90500, 0, 1910)]
    [InlineData(IncomeType.SalaryNonFixed, 90501, 4525, 1910)]
    // 9A／9B／51／5A: 10%, a tax of 2,000 or less is not withheld; NHI from 20,000.
    [InlineData(IncomeType.Professional, 19999, 0, 0)]
    [InlineData(IncomeType.Professional, 20000, 0, 422)]
    [InlineData(IncomeType.Professional, 20009, 0, 422)]
    [InlineData(IncomeType.Professional, 20010, 2001, 422)]
    [InlineData(IncomeType.Royalty, 30000, 3000, 633)]
    [InlineData(IncomeType.Rent, 25000, 2500, 528)]
    [InlineData(IncomeType.Interest, 100000, 10000, 2110)]
    // 91 獎金: 10%, no NHI. 92 其他所得: neither.
    [InlineData(IncomeType.Prize, 50000, 5000, 0)]
    [InlineData(IncomeType.Other, 50000, 0, 0)]
    // NHI is charged on at most 10,000,000 per payment.
    [InlineData(IncomeType.Professional, 12000000, 1200000, 211000)]
    public void Calculates_tax_and_nhi(IncomeType type, int gross, int tax, int nhi)
    {
        var r = WithholdingRules.Calculate(type, gross, P);
        Assert.Equal((tax, nhi, gross - tax - nhi), ((int)r.Tax, (int)r.Nhi, (int)r.Net));
        Assert.NotEmpty(r.TaxNote);
        Assert.NotEmpty(r.NhiNote);
    }

    [Fact]
    public void Notes_explain_exemptions()
    {
        Assert.Contains("未達起扣標準 NT$ 90,501", WithholdingRules.Calculate(IncomeType.SalaryNonFixed, 50000, P).TaxNote);
        Assert.Contains("不超過 NT$ 2,000", WithholdingRules.Calculate(IncomeType.Rent, 20000, P).TaxNote);
        Assert.Contains("以 NT$ 10,000,000 計算", WithholdingRules.Calculate(IncomeType.Rent, 10000001, P).NhiNote);
        var exempt = WithholdingRules.Calculate(IncomeType.Professional, 50000, P, nhiExempt: true);
        Assert.Equal(0m, exempt.Nhi);
        Assert.Contains("免扣補充保費", exempt.NhiNote);
        Assert.Contains("不收補充保費", WithholdingRules.Calculate(IncomeType.Prize, 50000, P).NhiNote);
    }

    [Fact]
    public void Gross_must_be_whole_positive_dollars()
    {
        Assert.Contains("大於 0", Assert.Throws<AccountingRuleException>(() => WithholdingRules.Calculate(IncomeType.Rent, 0, P)).Message);
        Assert.Contains("整數", Assert.Throws<AccountingRuleException>(() => WithholdingRules.Calculate(IncomeType.Rent, 100.5m, P)).Message);
    }

    [Fact]
    public void Codes_labels_and_accounts()
    {
        Assert.Equal(["50", "9A", "9B", "51", "5A", "91", "92"], Enum.GetValues<IncomeType>().Select(WithholdingRules.FormatCode));
        Assert.All(Enum.GetValues<IncomeType>(), t => Assert.NotEmpty(WithholdingRules.Label(t)));
        foreach (var template in new[] { ChartTemplate.Company, ChartTemplate.Freelancer })
        {
            var names = ChartTemplates.Get(template).Where(a => a.IsPostable).Select(a => a.Name).ToHashSet();
            Assert.All(Enum.GetValues<IncomeType>(), t => Assert.Contains(WithholdingRules.ExpenseAccountName(t), names));
            Assert.Contains("代扣所得稅", names);
            Assert.Contains("代扣二代健保補充保費", names);
        }
    }

    [Fact]
    public void Rounding_floors_tax_and_rounds_nhi()
    {
        Assert.Equal(2000m, RoundingRules.WithholdingTax(20009m, 0.10m));
        Assert.Equal(1910m, RoundingRules.NhiSupplement(90500m, 0.0211m));
        Assert.Equal(622m, RoundingRules.NhiSupplement(29500m, 0.0211m));
    }

    [Theory]
    [InlineData("A123456789", true)]
    [InlineData("a123456789", true)]
    [InlineData("F131104093", true)]
    [InlineData("A123456788", false)]
    [InlineData("A323456789", false)]
    [InlineData("1234567890", false)]
    [InlineData("A12345678", false)]
    [InlineData(null, false)]
    public void National_ids_use_the_check_digit(string? id, bool valid) => Assert.Equal(valid, NationalIdValidator.IsValid(id));
}
