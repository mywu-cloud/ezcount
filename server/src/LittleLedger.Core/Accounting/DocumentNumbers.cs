namespace LittleLedger.Core.Accounting;

/// <summary>
/// Document numbers: a letter for the type + YYYYMM + 4 digits, by document date, e.g. Q2026120001
/// (簡易記帳) or R2026120001 (收款單). Assigned when the document is created.
/// </summary>
public static class DocumentNumbers
{
    public static string Prefix(char type, DateOnly date) => $"{type}{date.Year:0000}{date.Month:00}";

    public static string Next(char type, DateOnly date, string? lastInMonth)
    {
        var prefix = Prefix(type, date);
        var seq = 0;
        if (lastInMonth is not null)
        {
            if (!lastInMonth.StartsWith(prefix, StringComparison.Ordinal) || lastInMonth.Length != prefix.Length + 4 ||
                !int.TryParse(lastInMonth.AsSpan(prefix.Length), out seq))
                throw new ArgumentException($"'{lastInMonth}' is not a document number of {prefix}.", nameof(lastInMonth));
        }
        if (seq >= 9999)
            throw new AccountingRuleException("DOC_NUMBER_EXHAUSTED", "本月單號已用完", "這個月的單據已超過 9999 張，請聯絡客服。", RuleViolationKind.Conflict);
        return $"{prefix}{seq + 1:0000}";
    }
}
