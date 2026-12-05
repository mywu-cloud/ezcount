using LittleLedger.Core.Backup;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Backups;

/// <summary>
/// Daily backups (02-architecture.md 自動備份). While the program runs it checks every hour
/// and backs up each company that has a backup password, has the schedule on and has no
/// scheduled backup yet today. Disable with Backup:SchedulerEnabled=false.
/// </summary>
public sealed class ScheduledBackupService(
    IServiceScopeFactory scopes, IConfiguration config, TimeProvider clock, ILogger<ScheduledBackupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Backup:SchedulerEnabled", true)) return;
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
            do
            {
                await RunDueAsync(scopes, clock, logger, stoppingToken);
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One pass over all companies; failures are logged per company and retried next hour.</summary>
    public static async Task<int> RunDueAsync(IServiceScopeFactory scopes, TimeProvider clock, ILogger logger, CancellationToken ct)
    {
        List<Guid> companies;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
            companies = await db.Companies.AsNoTracking()
                .Where(c => c.SandboxOf == null && c.BackupScheduleEnabled && c.BackupKeyId != null)
                .Select(c => c.Id).ToListAsync(ct);
        }

        var done = 0;
        foreach (var cid in companies)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
            var last = await db.Backups.Where(b => b.CompanyId == cid && b.Kind == BackupKind.Scheduled)
                .OrderByDescending(b => b.CreatedAt).Select(b => (DateTimeOffset?)b.CreatedAt).FirstOrDefaultAsync(ct);
            if (!BackupPolicy.IsScheduledBackupDue(last, clock.GetUtcNow())) continue;
            try
            {
                await scope.ServiceProvider.GetRequiredService<BackupService>().CreateAsync(cid, BackupKind.Scheduled, null, ct);
                done++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Scheduled backup of company {CompanyId} failed", cid);
            }
        }
        return done;
    }
}
