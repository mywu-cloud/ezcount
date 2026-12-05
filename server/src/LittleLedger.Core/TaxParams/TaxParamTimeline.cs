namespace LittleLedger.Core.TaxParams;

public sealed class TaxParamConflictException(string message) : Exception(message);

public enum TaxParamChange
{
    Added,
    Updated,
    Closed,
}

/// <summary>A row after merging, and what happened to it.</summary>
public sealed record MergedTaxParam(TaxParam Param, TaxParamChange Change, TaxParam? Before);

/// <summary>
/// Merges incoming rows into the existing timeline of each key. Rows are identified by
/// (key, effective_from): same value = unchanged, different value = correction. A new period
/// starting after an open-ended one closes it the day before. Any other overlap is refused.
/// </summary>
public static class TaxParamTimeline
{
    public static IReadOnlyList<MergedTaxParam> Merge(IReadOnlyCollection<TaxParam> existing, IReadOnlyCollection<TaxParam> incoming)
    {
        foreach (var dup in incoming.GroupBy(p => (p.Key, p.EffectiveFrom)).Where(g => g.Count() > 1))
            throw new TaxParamConflictException($"更新包中「{dup.Key.Key}」自 {dup.Key.EffectiveFrom:yyyy-MM-dd} 起重複出現。");
        foreach (var p in incoming)
            if (p.EffectiveTo is { } to && to < p.EffectiveFrom)
                throw new TaxParamConflictException($"「{p.Key}」的結束日早於生效日。");

        var changes = new List<MergedTaxParam>();
        foreach (var key in incoming.Select(p => p.Key).Distinct())
        {
            var timeline = existing.Where(p => p.Key == key).ToDictionary(p => p.EffectiveFrom);
            foreach (var p in incoming.Where(p => p.Key == key))
            {
                if (timeline.TryGetValue(p.EffectiveFrom, out var current))
                {
                    if (current == p) continue;
                    changes.Add(new MergedTaxParam(p, TaxParamChange.Updated, current));
                }
                else
                {
                    changes.Add(new MergedTaxParam(p, TaxParamChange.Added, null));
                }
                timeline[p.EffectiveFrom] = p;
            }

            var ordered = timeline.Values.OrderBy(p => p.EffectiveFrom).ToList();
            for (var i = 0; i < ordered.Count - 1; i++)
            {
                var (prev, next) = (ordered[i], ordered[i + 1]);
                if (prev.EffectiveTo is null)
                {
                    var closed = prev with { EffectiveTo = next.EffectiveFrom.AddDays(-1) };
                    var index = changes.FindIndex(c => c.Param.Key == key && c.Param.EffectiveFrom == prev.EffectiveFrom);
                    if (index >= 0) changes[index] = changes[index] with { Param = closed };
                    else changes.Add(new MergedTaxParam(closed, TaxParamChange.Closed, prev));
                    ordered[i] = closed;
                }
                else if (prev.EffectiveTo >= next.EffectiveFrom)
                {
                    throw new TaxParamConflictException(
                        $"「{key}」的期間重疊：{prev.EffectiveFrom:yyyy-MM-dd}～{prev.EffectiveTo:yyyy-MM-dd} 與自 {next.EffectiveFrom:yyyy-MM-dd} 起的設定。");
                }
            }
        }
        return changes;
    }

    /// <summary>The row in force on <paramref name="date"/>, if any.</summary>
    public static TaxParam? Find(IEnumerable<TaxParam> rows, string key, DateOnly date) =>
        rows.Where(p => p.Key == key && p.AppliesOn(date)).MaxBy(p => p.EffectiveFrom);
}
