namespace LittleLedger.Core.Validation;

/// <summary>
/// 統一編號檢核（財政部 2023 年起的規則）：8 碼數字，各碼依權數 1,2,1,2,1,2,4,1 相乘，
/// 乘積的十位與個位相加後總和可被 5 整除。第 7 碼為 7 時其乘積 28 → 10，
/// 10 可視為 1 或 0，任一成立即有效。
/// </summary>
public static class TaxIdValidator
{
    private static readonly int[] Weights = [1, 2, 1, 2, 1, 2, 4, 1];

    public static bool IsValid(string? taxId)
    {
        if (taxId is null || taxId.Length != 8) return false;
        foreach (var c in taxId)
        {
            if (c is < '0' or > '9') return false;
        }

        var sum = 0;
        for (var i = 0; i < 8; i++)
        {
            var product = (taxId[i] - '0') * Weights[i];
            var digits = product / 10 + product % 10;
            // Only 7 × 4 = 28 gives a two-digit result (10); add its digits again → 1.
            if (digits >= 10) digits = digits / 10 + digits % 10;
            sum += digits;
        }

        if (sum % 5 == 0) return true;
        // 7th digit is 7: 7 × 4 = 28 → 2 + 8 = 10, counted above as 1 + 0 = 1; it may also count as 0.
        return taxId[6] == '7' && (sum - 1) % 5 == 0;
    }
}
