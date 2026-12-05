namespace LittleLedger.Core;

/// <summary>
/// Single place for the product's display name and edition. The brand is not final
/// (小帳房 / 易計通), so every user-facing reference must read from here.
/// </summary>
public static class ProductInfo
{
    public const string Name = "小帳房";
    public const string EnglishName = "LittleLedger";

    /// <summary>Application version reported by the API. Kept in sync with the desktop app.</summary>
    public const string Version = "0.1.0";
}
