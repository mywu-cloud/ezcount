using LittleLedger.Core.Accounting;

namespace LittleLedger.Core.Withholding;

/// <summary>所得類別 with its 所得格式代號 (財政部扣免繳憑單).</summary>
public enum IncomeType
{
    /// <summary>50 兼職所得及非每月給付之薪資.</summary>
    SalaryNonFixed,
    /// <summary>9A 執行業務報酬.</summary>
    Professional,
    /// <summary>9B 稿費、版稅、講演鐘點費等.</summary>
    Royalty,
    /// <summary>51 租賃所得.</summary>
    Rent,
    /// <summary>5A 利息所得 (non-financial-institution).</summary>
    Interest,
    /// <summary>91 競技、競賽及機會中獎獎金.</summary>
    Prize,
    /// <summary>92 其他所得 (no withholding, still reported).</summary>
    Other,
}

/// <summary>The legal numbers in force on the payment date, all from tax_params (CLAUDE.md rule 7).</summary>
public sealed record WithholdingParams(
    decimal SalaryRate,
    decimal SalaryThreshold,
    decimal OtherRate,
    decimal SmallTaxExempt,
    decimal NhiRate,
    decimal NhiThreshold,
    decimal NhiCap,
    decimal MinWageMonthly);

public sealed record WithholdingResult(decimal Tax, decimal Nhi, decimal Net, string TaxNote, string NhiNote);

/// <summary>
/// 扣繳與二代健保補充保費 for payments to resident individuals (B6). Rules (115 年度):
/// <list type="bullet">
/// <item>50 非固定薪資：給付額達起扣標準（薪資所得扣繳稅額表無配偶及受扶養親屬者之起扣點）扣 5%，否則免扣。</item>
/// <item>9A、9B、51、5A、91：扣 10%；每次應扣稅額不超過 2,000 元免扣（所得稅扣繳辦法）。</item>
/// <item>92：不扣繳，仍應列單申報。</item>
/// <item>補充保費 2.11%：兼職薪資單次達基本工資；執行業務、租金、利息單次達 20,000 元；單次超過 1,000 萬以 1,000 萬計。獎金（91）與其他所得不收。</item>
/// </list>
/// </summary>
public static class WithholdingRules
{
    public static string FormatCode(IncomeType type) => type switch
    {
        IncomeType.SalaryNonFixed => "50",
        IncomeType.Professional => "9A",
        IncomeType.Royalty => "9B",
        IncomeType.Rent => "51",
        IncomeType.Interest => "5A",
        IncomeType.Prize => "91",
        _ => "92",
    };

    public static string Label(IncomeType type) => type switch
    {
        IncomeType.SalaryNonFixed => "兼職或非每月薪資",
        IncomeType.Professional => "執行業務報酬",
        IncomeType.Royalty => "稿費、版稅、講演費",
        IncomeType.Rent => "租金",
        IncomeType.Interest => "利息",
        IncomeType.Prize => "競賽獎金",
        _ => "其他所得",
    };

    /// <summary>The expense account name used by default when recording the payment.</summary>
    public static string ExpenseAccountName(IncomeType type) => type switch
    {
        IncomeType.SalaryNonFixed => "薪資支出",
        IncomeType.Professional or IncomeType.Royalty => "勞務費",
        IncomeType.Rent => "租金支出",
        IncomeType.Interest => "利息費用",
        _ => "其他費用",
    };

    public static WithholdingResult Calculate(IncomeType type, decimal gross, WithholdingParams p, bool nhiExempt = false)
    {
        if (gross <= 0) throw new AccountingRuleException("INVALID_WITHHOLDING", "請輸入給付金額", "給付總額必須大於 0。");
        if (decimal.Truncate(gross) != gross)
            throw new AccountingRuleException("INVALID_WITHHOLDING", "給付金額要是整數", "扣免繳憑單以元為單位，給付總額請輸入整數。");

        decimal tax;
        string taxNote;
        switch (type)
        {
            case IncomeType.SalaryNonFixed:
                if (gross < p.SalaryThreshold)
                {
                    tax = 0;
                    taxNote = $"未達起扣標準 {RoundingRules.Display(p.SalaryThreshold)}，免扣繳（仍應列單申報）。";
                }
                else
                {
                    tax = RoundingRules.WithholdingTax(gross, p.SalaryRate);
                    taxNote = $"按給付額扣取 {Percent(p.SalaryRate)}。";
                }
                break;
            case IncomeType.Other:
                tax = 0;
                taxNote = "其他所得不扣繳，仍應列單申報。";
                break;
            default:
                var computed = RoundingRules.WithholdingTax(gross, p.OtherRate);
                if (computed <= p.SmallTaxExempt)
                {
                    tax = 0;
                    taxNote = $"應扣稅額 {RoundingRules.Display(computed)} 不超過 {RoundingRules.Display(p.SmallTaxExempt)}，免扣繳（仍應列單申報）。";
                }
                else
                {
                    tax = computed;
                    taxNote = $"按給付額扣取 {Percent(p.OtherRate)}。";
                }
                break;
        }

        decimal nhi;
        string nhiNote;
        var threshold = type == IncomeType.SalaryNonFixed ? p.MinWageMonthly : p.NhiThreshold;
        if (type is IncomeType.Prize or IncomeType.Other)
        {
            nhi = 0;
            nhiNote = "這類所得不收補充保費。";
        }
        else if (nhiExempt)
        {
            nhi = 0;
            nhiNote = "所得人符合免扣補充保費的身分（請保存證明文件）。";
        }
        else if (gross < threshold)
        {
            nhi = 0;
            nhiNote = $"單次給付未達 {RoundingRules.Display(threshold)}，不收補充保費。";
        }
        else
        {
            var basis = Math.Min(gross, p.NhiCap);
            nhi = RoundingRules.NhiSupplement(basis, p.NhiRate);
            nhiNote = gross > p.NhiCap
                ? $"單次給付超過 {RoundingRules.Display(p.NhiCap)}，以 {RoundingRules.Display(p.NhiCap)} 計算 {Percent(p.NhiRate)}。"
                : $"按給付額扣取 {Percent(p.NhiRate)}。";
        }

        return new WithholdingResult(tax, nhi, gross - tax - nhi, taxNote, nhiNote);
    }

    private static string Percent(decimal rate) => $"{rate * 100:0.##}%";
}
