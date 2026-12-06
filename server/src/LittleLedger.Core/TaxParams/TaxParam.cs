using System.Globalization;
using System.Text.Json;

namespace LittleLedger.Core.TaxParams;

/// <summary>
/// One regulated number for a period (03-data-model.md tax_params). <see cref="Value"/> is JSON:
/// a string for decimals ("0.05", "29500") so no floating point is involved, or an object/array
/// for tables (brackets) added by later packages.
/// </summary>
public sealed record TaxParam(string Key, string Value, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string Source)
{
    public bool AppliesOn(DateOnly date) => EffectiveFrom <= date && (EffectiveTo is null || date <= EffectiveTo);

    public decimal AsDecimal()
    {
        using var doc = JsonDocument.Parse(Value);
        if (doc.RootElement.ValueKind == JsonValueKind.String &&
            decimal.TryParse(doc.RootElement.GetString(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d))
            return d;
        throw new InvalidOperationException($"Tax parameter '{Key}' is not a decimal string.");
    }

    public static string DecimalValue(decimal value) => JsonSerializer.Serialize(value.ToString(CultureInfo.InvariantCulture));
}

/// <summary>Keys used by the program. Packages may add more; unknown keys are stored but unused.</summary>
public static class TaxParamKeys
{
    public const string VatRate = "vat_rate";
    public const string MinWageMonthly = "min_wage_monthly";
    public const string MinWageHourly = "min_wage_hourly";
    public const string LaborInsuranceRate = "labor_insurance_rate";
    public const string LaborInsuranceEmployeeShare = "labor_insurance_employee_share";
    public const string NhiRate = "nhi_rate";
    public const string NhiSupplementRate = "nhi_supplement_rate";
    public const string NhiSupplementThreshold = "nhi_supplement_threshold";
    public const string NhiSupplementCap = "nhi_supplement_cap";
    public const string WithholdingSalaryRate = "withholding_salary_nonfixed_rate";
    public const string WithholdingSalaryThreshold = "withholding_salary_threshold";
    public const string WithholdingOtherRate = "withholding_resident_rate";
    public const string WithholdingSmallTaxExempt = "withholding_small_tax_exempt";
    public const string LaborPensionEmployerRate = "labor_pension_employer_rate";
    public const string CorporateIncomeTaxRate = "corporate_income_tax_rate";
    public const string BooksRetentionYears = "books_retention_years";
    public const string VouchersRetentionYears = "vouchers_retention_years";
    public const string EInvoiceB2cUploadHours = "einvoice_b2c_upload_hours";
    public const string EInvoiceB2bUploadDays = "einvoice_b2b_upload_days";

    public static bool IsValidKey(string? key) =>
        key is { Length: >= 1 and <= 50 } && key.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');
}
