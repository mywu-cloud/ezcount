using System.Text.RegularExpressions;

namespace LittleLedger.Core.Validation;

/// <summary>
/// 民國日期 (06-taiwan-compliance.md): 1151205, 115/12/05, 115-12-05, 115.12.05, 2026/12/05,
/// 2026-12-05 and 20261205. Same rules as the client's lib/rocDate.ts.
/// </summary>
public static partial class RocDate
{
    public const int Offset = 1911;

    public static DateOnly? Parse(string? input)
    {
        var s = (input ?? "").Trim();
        var m = Compact().Match(s);
        if (m.Success)
            return s.Length == 8
                ? Make(int.Parse(s[..4]), int.Parse(s[4..6]), int.Parse(s[6..]))
                : Make(int.Parse(s[..^4]) + Offset, int.Parse(s[^4..^2]), int.Parse(s[^2..]));
        m = Separated().Match(s);
        if (!m.Success) return null;
        var yearText = m.Groups[1].Value;
        var year = int.Parse(yearText) + (yearText.Length == 4 ? 0 : Offset);
        return Make(year, int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
    }

    private static DateOnly? Make(int year, int month, int day) =>
        year is >= 1912 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? new DateOnly(year, month, day)
            : null;

    [GeneratedRegex(@"^\d{7,8}$")]
    private static partial Regex Compact();

    [GeneratedRegex(@"^(\d{2,4})[/\-.](\d{1,2})[/\-.](\d{1,2})$")]
    private static partial Regex Separated();
}
