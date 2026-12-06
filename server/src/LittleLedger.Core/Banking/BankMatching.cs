namespace LittleLedger.Core.Banking;

/// <summary>An unmatched statement line: positive amount = money in.</summary>
public sealed record MatchLine(Guid Id, DateOnly Date, decimal Amount);

/// <summary>A document that moved money through the same bank account, signed the same way.</summary>
public sealed record MatchCandidate(Guid Id, string DocNo, DateOnly Date, decimal Amount);

/// <summary>
/// 自動配對 (B5): a statement line and a document match when the signed amounts are equal and
/// the dates are at most 3 days apart. Each line and each document is used once; lines are taken
/// in date order and get the closest-dated document (then the lowest document number).
/// </summary>
public static class BankMatching
{
    public const int DayTolerance = 3;

    public static IReadOnlyDictionary<Guid, Guid> Match(IEnumerable<MatchLine> lines, IEnumerable<MatchCandidate> candidates)
    {
        var free = candidates.ToList();
        var result = new Dictionary<Guid, Guid>();
        foreach (var line in lines.OrderBy(l => l.Date).ThenBy(l => l.Id))
        {
            var best = free
                .Where(c => c.Amount == line.Amount && Math.Abs(c.Date.DayNumber - line.Date.DayNumber) <= DayTolerance)
                .OrderBy(c => Math.Abs(c.Date.DayNumber - line.Date.DayNumber))
                .ThenBy(c => c.DocNo, StringComparer.Ordinal)
                .FirstOrDefault();
            if (best is null) continue;
            result[line.Id] = best.Id;
            free.Remove(best);
        }
        return result;
    }

    /// <summary>Account numbers are shown masked: only the last 4 digits.</summary>
    public static string Mask(string last4) => $"****{last4}";

    /// <summary>Digits (and dashes) only, 6–20 digits; returns the digits or null.</summary>
    public static string? NormalizeAccountNo(string? input)
    {
        var s = (input ?? "").Trim().Replace("-", "").Replace(" ", "");
        return s.Length is >= 6 and <= 20 && s.All(char.IsAsciiDigit) ? s : null;
    }
}
