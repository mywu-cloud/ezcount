namespace LittleLedger.Core.Backup;

public enum BackupKind
{
    /// <summary>Started by a person.</summary>
    Manual,

    /// <summary>The daily automatic backup.</summary>
    Scheduled,

    /// <summary>Taken automatically right before a restore replaces the book.</summary>
    PreRestore,

    /// <summary>A .llbak file brought in from elsewhere (another computer, a USB drive).</summary>
    Imported,
}

public sealed record BackupInfo(Guid Id, DateTimeOffset CreatedAt, BackupKind Kind);

/// <summary>
/// 02-architecture.md 自動備份: daily, keep 30 days plus one per month. Only scheduled backups
/// are ever removed; manual and pre-restore backups are kept until someone deletes them.
/// Dates are calendar days in Taiwan time.
/// </summary>
public static class BackupPolicy
{
    public const int KeepDays = 30;

    public static readonly TimeZoneInfo Taipei = ResolveTaipei();

    private static TimeZoneInfo ResolveTaipei()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"); }
    }

    public static DateOnly LocalDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Taipei).DateTime);

    /// <summary>A scheduled backup is due when none was taken today.</summary>
    public static bool IsScheduledBackupDue(DateTimeOffset? lastScheduled, DateTimeOffset now) =>
        lastScheduled is null || LocalDate(lastScheduled.Value) < LocalDate(now);

    /// <summary>
    /// Scheduled backups older than 30 days are removed, except the latest one of each
    /// calendar month, which is kept indefinitely.
    /// </summary>
    public static IReadOnlyList<Guid> SelectForDeletion(IEnumerable<BackupInfo> backups, DateTimeOffset now)
    {
        var cutoff = LocalDate(now).AddDays(-KeepDays);
        var scheduled = backups.Where(b => b.Kind == BackupKind.Scheduled).ToList();
        var monthlyKeepers = scheduled
            .GroupBy(b => { var d = LocalDate(b.CreatedAt); return (d.Year, d.Month); })
            .Select(g => g.MaxBy(b => b.CreatedAt)!.Id)
            .ToHashSet();
        return scheduled
            .Where(b => LocalDate(b.CreatedAt) < cutoff && !monthlyKeepers.Contains(b.Id))
            .Select(b => b.Id)
            .ToList();
    }
}
