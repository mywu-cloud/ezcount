using System.Globalization;

namespace LittleLedger.Core.Accounting;

/// <summary>
/// The only place rounding rules live (CLAUDE.md rule 8). Taiwan practice: 四捨五入
/// (half away from zero), never banker's rounding.
/// </summary>
public static class RoundingRules
{
    public const int MoneyDecimals = 2;

    /// <summary>Ledger amounts: 2 decimals, half away from zero.</summary>
    public static decimal Money(decimal amount) => decimal.Round(amount, MoneyDecimals, MidpointRounding.AwayFromZero);

    /// <summary>Whole New Taiwan dollars (營業稅額、發票金額): half away from zero.</summary>
    public static decimal WholeDollars(decimal amount) => decimal.Round(amount, 0, MidpointRounding.AwayFromZero);

    /// <summary>Tax on an amount at a rate, rounded to whole dollars (e.g. 5% 營業稅).</summary>
    public static decimal Tax(decimal amount, decimal rate) => WholeDollars(amount * rate);

    /// <summary>
    /// 扣繳稅額 (B6): whole dollars, 尾數不滿 1 元無條件捨去 (the withholding guides of the
    /// 國稅局; 上線前複核). Never rounds up what is taken from the payee.
    /// </summary>
    public static decimal WithholdingTax(decimal amount, decimal rate) => decimal.Floor(amount * rate);

    /// <summary>二代健保補充保費 (B6): whole dollars, 元以下四捨五入 (上線前複核).</summary>
    public static decimal NhiSupplement(decimal amount, decimal rate) => WholeDollars(amount * rate);

    /// <summary>True when the amount needs no rounding to be stored as money (at most 2 decimals).</summary>
    /// <summary>Share of a total in percent, 2 places (報表的百分比欄); null when the total is zero.</summary>
    public static decimal? Percent(decimal part, decimal whole) =>
        whole == 0 ? null : decimal.Round(part * 100m / whole, 2, MidpointRounding.AwayFromZero);

    public static bool IsMoney(decimal amount) => Money(amount) == amount;

    /// <summary>Display form NT$ 12,345 with negatives in parentheses (CLAUDE.md 金額顯示).</summary>
    public static string Display(decimal amount)
    {
        var abs = decimal.Abs(amount);
        var text = abs == decimal.Truncate(abs)
            ? abs.ToString("#,0", CultureInfo.InvariantCulture)
            : abs.ToString("#,0.00", CultureInfo.InvariantCulture);
        return amount < 0 ? $"NT$ ({text})" : $"NT$ {text}";
    }
}
