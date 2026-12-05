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

    /// <summary>Whole New Taiwan dollars (營業稅額、發票金額、薪資扣繳): half away from zero.</summary>
    public static decimal WholeDollars(decimal amount) => decimal.Round(amount, 0, MidpointRounding.AwayFromZero);

    /// <summary>Tax on an amount at a rate, rounded to whole dollars (e.g. 5% 營業稅).</summary>
    public static decimal Tax(decimal amount, decimal rate) => WholeDollars(amount * rate);

    /// <summary>True when the amount needs no rounding to be stored as money (at most 2 decimals).</summary>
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
