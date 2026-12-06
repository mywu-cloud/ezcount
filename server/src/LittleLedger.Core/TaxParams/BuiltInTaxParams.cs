namespace LittleLedger.Core.TaxParams;

/// <summary>
/// Parameters shipped inside the program (06-taiwan-compliance.md, 2026 baseline). Values that
/// did not change in 2026 are given from 2025-01-01 so earlier dates resolve too.
/// 06-taiwan-compliance.md: every value must be re-checked against the latest official
/// announcements before release; later changes arrive as signed update packages.
/// </summary>
public static class BuiltInTaxParams
{
    public const string PackageId = "builtin-2026.12.2";
    public static readonly DateTimeOffset IssuedAt = new(2026, 12, 5, 0, 0, 0, TimeSpan.FromHours(8));

    private static readonly DateOnly Y2025 = new(2025, 1, 1);
    private static readonly DateOnly Y2026 = new(2026, 1, 1);
    private static readonly DateOnly Y2027 = new(2027, 1, 1);

    private const string Mof = "財政部";
    private const string Mol = "勞動部";
    private const string Nhia = "衛生福利部中央健康保險署";

    public static IReadOnlyList<TaxParam> All { get; } =
    [
        D(TaxParamKeys.VatRate, 0.05m, Y2025, null, $"{Mof}：加值型營業稅稅率 5%"),

        // 最低工資：114 年 28,590／190；115 年 29,500／196（勞動部 114-09-26 審議、行政院核定）；
        // 116 年 30,900／205（115-09-24 最低工資審議會決議）。
        D(TaxParamKeys.MinWageMonthly, 28590m, Y2025, new DateOnly(2025, 12, 31), $"{Mol}：114 年每月最低工資"),
        D(TaxParamKeys.MinWageMonthly, 29500m, Y2026, new DateOnly(2026, 12, 31), $"{Mol}：115 年每月最低工資"),
        D(TaxParamKeys.MinWageMonthly, 30900m, Y2027, null, $"{Mol}：116 年每月最低工資"),
        D(TaxParamKeys.MinWageHourly, 190m, Y2025, new DateOnly(2025, 12, 31), $"{Mol}：114 年每小時最低工資"),
        D(TaxParamKeys.MinWageHourly, 196m, Y2026, new DateOnly(2026, 12, 31), $"{Mol}：115 年每小時最低工資"),
        D(TaxParamKeys.MinWageHourly, 205m, Y2027, null, $"{Mol}：116 年每小時最低工資"),

        D(TaxParamKeys.LaborInsuranceRate, 0.125m, Y2025, null, $"{Mol}：勞工保險普通事故保險費率 12.5%（上線前複核）"),
        D(TaxParamKeys.LaborInsuranceEmployeeShare, 0.20m, Y2025, null, $"{Mol}：勞保費勞工負擔 20%（上線前複核）"),
        D(TaxParamKeys.NhiRate, 0.0517m, Y2025, null, $"{Nhia}：全民健康保險費率 5.17%（上線前複核）"),
        D(TaxParamKeys.NhiSupplementRate, 0.0211m, Y2025, null, $"{Nhia}：二代健保補充保險費率 2.11%（上線前複核）"),
        D(TaxParamKeys.NhiSupplementThreshold, 20000m, Y2025, null, $"{Nhia}：執行業務、租金、利息、股利單次給付達 20,000 元扣補充保費"),
        D(TaxParamKeys.NhiSupplementCap, 10000000m, Y2025, null, $"{Nhia}：補充保費單次給付上限 1,000 萬元"),
        D(TaxParamKeys.WithholdingSalaryRate, 0.05m, Y2025, null, $"{Mof}：兼職所得及非每月給付之薪資按給付額扣取 5%"),
        D(TaxParamKeys.WithholdingSalaryThreshold, 88501m, Y2025, new DateOnly(2025, 12, 31), $"{Mof}：114 年度薪資所得扣繳稅額表無配偶及受扶養親屬者起扣標準"),
        D(TaxParamKeys.WithholdingSalaryThreshold, 90501m, Y2026, null, $"{Mof}：115 年度薪資所得扣繳稅額表無配偶及受扶養親屬者起扣標準"),
        D(TaxParamKeys.WithholdingOtherRate, 0.10m, Y2025, null, $"{Mof}：居住者執行業務、租賃、利息、競賽獎金扣繳率 10%"),
        D(TaxParamKeys.WithholdingSmallTaxExempt, 2000m, Y2025, null, $"{Mof}：所得稅扣繳辦法－每次應扣繳稅額不超過 2,000 元免予扣繳"),
        D(TaxParamKeys.LaborPensionEmployerRate, 0.06m, Y2025, null, $"{Mol}：勞工退休金雇主提繳率不低於 6%"),
        D(TaxParamKeys.CorporateIncomeTaxRate, 0.20m, Y2025, null, $"{Mof}：營利事業所得稅稅率 20%"),
        D(TaxParamKeys.BooksRetentionYears, 10m, Y2025, null, "商業會計法：帳簿保存年限（上線前複核）"),
        D(TaxParamKeys.VouchersRetentionYears, 5m, Y2025, null, "商業會計法：會計憑證保存年限（上線前複核）"),
        D(TaxParamKeys.EInvoiceB2cUploadHours, 48m, Y2026, null, $"{Mof}：B2C 電子發票開立後上傳期限（小時）"),
        D(TaxParamKeys.EInvoiceB2bUploadDays, 7m, Y2026, null, $"{Mof}：B2B 電子發票開立後上傳期限（日）"),
    ];

    private static TaxParam D(string key, decimal value, DateOnly from, DateOnly? to, string source) =>
        new(key, TaxParam.DecimalValue(value), from, to, source);
}
