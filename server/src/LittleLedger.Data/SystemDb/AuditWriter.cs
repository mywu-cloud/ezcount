using System.Text.Json;
using LittleLedger.Core.Audit;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Data.SystemDb;

/// <summary>
/// Appends audit_log rows with the SHA-256 hash chain. Must be called inside the same
/// write transaction as the change it records, so the chain head cannot race.
/// </summary>
public sealed class AuditWriter(SystemDbContext db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = LittleLedger.Core.Serialization.LedgerJson.Storage;

    public static string Device { get; } = Environment.MachineName;

    public async Task AppendAsync(
        string action,
        string entity,
        string? entityId,
        object? before,
        object? after,
        Guid? companyId = null,
        Guid? userId = null,
        CancellationToken ct = default)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Audit entries must be written inside a transaction.");

        var prevHash = await db.AuditLog.OrderByDescending(x => x.Id).Select(x => x.Hash).FirstOrDefaultAsync(ct)
                       ?? AuditHash.Genesis;
        var record = new AuditRecord(
            companyId,
            userId,
            clock.GetUtcNow(),
            Device,
            action,
            entity,
            entityId,
            before is null ? null : JsonSerializer.Serialize(before, Json),
            after is null ? null : JsonSerializer.Serialize(after, Json));

        db.AuditLog.Add(new AuditLogEntry
        {
            CompanyId = record.CompanyId,
            UserId = record.UserId,
            At = record.At,
            Device = record.Device,
            Action = record.Action,
            Entity = record.Entity,
            EntityId = record.EntityId,
            Before = record.Before,
            After = record.After,
            PrevHash = prevHash,
            Hash = AuditHash.Compute(prevHash, record),
        });
        await db.SaveChangesAsync(ct);
    }
}
