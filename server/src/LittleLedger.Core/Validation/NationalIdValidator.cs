namespace LittleLedger.Core.Validation;

/// <summary>
/// 國民身分證統一編號: 1 letter + 1 (男) or 2 (女) + 8 digits, with the check digit of the
/// 內政部 rule (the letter maps to two digits; weights 1,9,8,7,6,5,4,3,2,1,1; sum divisible by 10).
/// </summary>
public static class NationalIdValidator
{
    // A=10 … Z=33 in the official (non-alphabetical) order.
    private const string Letters = "ABCDEFGHJKLMNPQRSTUVXYWZIO";

    public static bool IsValid(string? id)
    {
        if (id is not { Length: 10 }) return false;
        var letter = Letters.IndexOf(char.ToUpperInvariant(id[0]));
        if (letter < 0 || id[1] is not ('1' or '2') || !id[1..].All(char.IsAsciiDigit)) return false;
        var code = letter + 10;
        var sum = code / 10 + code % 10 * 9;
        for (var i = 1; i < 9; i++) sum += (id[i] - '0') * (9 - i);
        sum += id[9] - '0';
        return sum % 10 == 0;
    }
}
