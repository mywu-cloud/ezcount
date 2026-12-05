using LittleLedger.Core.Backup;

namespace LittleLedger.Core.Tests;

public class BackupPolicyTests
{
    // 2026-12-05 10:00 in Taipei.
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 2, 0, 0, TimeSpan.Zero);

    private static BackupInfo Daily(DateOnly day, BackupKind kind = BackupKind.Scheduled) =>
        new(Guid.NewGuid(), new DateTimeOffset(day.ToDateTime(new TimeOnly(1, 0)), TimeSpan.Zero), kind);

    [Fact]
    public void Due_once_per_taipei_calendar_day()
    {
        Assert.True(BackupPolicy.IsScheduledBackupDue(null, Now));
        Assert.False(BackupPolicy.IsScheduledBackupDue(Now.AddHours(-1), Now));
        // 2026-12-04 17:00 UTC is already 12-05 01:00 in Taipei.
        Assert.False(BackupPolicy.IsScheduledBackupDue(new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero), Now));
        Assert.True(BackupPolicy.IsScheduledBackupDue(new DateTimeOffset(2026, 12, 4, 15, 59, 0, TimeSpan.Zero), Now));
    }

    [Fact]
    public void Keeps_thirty_days_plus_the_last_backup_of_each_month()
    {
        var today = BackupPolicy.LocalDate(Now);
        var backups = Enumerable.Range(0, 120).Select(i => Daily(today.AddDays(-i))).ToList();

        var deleted = BackupPolicy.SelectForDeletion(backups, Now).ToHashSet();
        var kept = backups.Where(b => !deleted.Contains(b.Id)).Select(b => BackupPolicy.LocalDate(b.CreatedAt)).ToList();

        // Last 31 days (today and the 30 before it) are all kept.
        Assert.All(Enumerable.Range(0, 31), i => Assert.Contains(today.AddDays(-i), kept));
        // Older: only the last day of each month survives.
        var older = kept.Where(d => d < today.AddDays(-30)).Order().ToList();
        Assert.Equal([new DateOnly(2026, 8, 31), new DateOnly(2026, 9, 30), new DateOnly(2026, 10, 31)], older);
    }

    [Fact]
    public void Manual_and_pre_restore_backups_are_never_removed()
    {
        var old = BackupPolicy.LocalDate(Now).AddDays(-200);
        var manual = Daily(old, BackupKind.Manual);
        var preRestore = Daily(old.AddDays(1), BackupKind.PreRestore);
        var scheduledA = Daily(old.AddDays(2));
        var scheduledB = Daily(old.AddDays(3));

        var deleted = BackupPolicy.SelectForDeletion([manual, preRestore, scheduledA, scheduledB], Now);

        Assert.Equal([scheduledA.Id], deleted);
    }
}
