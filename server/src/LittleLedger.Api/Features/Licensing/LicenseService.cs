using System.Security.Cryptography;
using System.Threading.Channels;
using LittleLedger.Api.Features.Periods;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Licensing;
using LittleLedger.Data;
using LittleLedger.Data.SystemDb;

namespace LittleLedger.Api.Features.Licensing;

/// <summary>Public keys whose licence files are accepted. Tests replace this registration.</summary>
public interface ILicenseTrust
{
    IReadOnlyDictionary<string, byte[]> Keys { get; }
}

/// <summary>
/// <see cref="LicenseSigningKeys.Production"/>, plus — in Debug builds only — a developer's own key from
/// <c>Licensing:DevelopmentPublicKey</c> ("keyId:base64", printed by tools/license/license.mjs keygen).
/// Release builds ignore that setting, so a development key can never unlock a shipped app.
/// </summary>
public sealed class ProductionLicenseTrust : ILicenseTrust
{
    public ProductionLicenseTrust(IConfiguration config)
    {
        var keys = new Dictionary<string, byte[]>(LicenseSigningKeys.Production);
#if DEBUG
        if (config["Licensing:DevelopmentPublicKey"] is { Length: > 0 } dev && dev.Split(':', 2) is [var id, var key])
            keys[id] = Convert.FromBase64String(key);
#endif
        Keys = keys;
    }

    public IReadOnlyDictionary<string, byte[]> Keys { get; }
}

/// <summary>What the installation runs as now, and why.</summary>
public sealed record LicenseState(Edition Edition, LicenseFile? License, string? Problem, LicenseLimits Limits);

/// <summary>
/// The installed licence (T2): <c>{data}/license.lllic</c>, verified every time it is read (the result is
/// cached per file hash), so a changed byte drops the installation back to the trial at once and the
/// problem is written to the audit log (01-product-and-trial.md 驗收 9). Without a file: the trial.
/// </summary>
public sealed class LicenseService(StorageOptions storage, ILicenseTrust trust, TimeProvider clock, LicenseAuditQueue auditQueue) : IEditionProvider
{
    public const string FileName = "license.lllic";
    private readonly Lock _gate = new();
    private (string Hash, LicenseFile? License, string? Problem)? _cache;

    public string FilePath => Path.Combine(storage.ResolveDataDirectory(), FileName);

    public LicenseState GetState()
    {
        byte[] bytes;
        try
        {
            if (!File.Exists(FilePath)) return new LicenseState(Edition.Trial, null, null, LicenseLimits.None);
            bytes = File.ReadAllBytes(FilePath);
        }
        catch (IOException)
        {
            return new LicenseState(Edition.Trial, null, "LICENSE_UNREADABLE", LicenseLimits.None);
        }
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        LicenseFile? license;
        string? problem;
        lock (_gate)
        {
            if (_cache is { } c && c.Hash == hash)
            {
                (license, problem) = (c.License, c.Problem);
            }
            else
            {
                try
                {
                    (license, problem) = (LicenseFile.Open(bytes, trust.Keys), null);
                }
                catch (LicenseException e)
                {
                    (license, problem) = (null, e.Code);
                    // Once per distinct file: the background writer records it (we may be inside a transaction here).
                    auditQueue.Enqueue(new LicenseAuditEvent("license_invalid", new { code = e.Code, sha256 = hash, reason = e.Message }));
                }
                _cache = (hash, license, problem);
            }
        }
        if (license is null) return new LicenseState(Edition.Trial, null, problem, LicenseLimits.None);
        var today = PeriodEndpoints.Today(clock);
        return license.IsExpired(today)
            ? new LicenseState(Edition.Trial, license, "LICENSE_EXPIRED", LicenseLimits.None)
            : new LicenseState(license.Edition, license, null, new LicenseLimits(license.Seats, license.Books));
    }

    public Task<Edition> GetCurrentEditionAsync(CancellationToken ct = default) => Task.FromResult(GetState().Edition);

    public Task<LicenseLimits> GetLimitsAsync(CancellationToken ct = default) => Task.FromResult(GetState().Limits);

    /// <summary>Checks a licence file without installing it.</summary>
    public LicenseFile Verify(byte[] bytes) => LicenseFile.Open(bytes, trust.Keys);

    /// <summary>Installs a checked licence file, replacing the old one in one step.</summary>
    public void Install(byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".new";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, FilePath, overwrite: true);
        lock (_gate) _cache = null;
    }
}

public sealed record LicenseAuditEvent(string Action, object After);

/// <summary>Audit entries found while reading the licence, written outside the caller's transaction.</summary>
public sealed class LicenseAuditQueue
{
    private readonly Channel<LicenseAuditEvent> _channel = Channel.CreateUnbounded<LicenseAuditEvent>();

    public void Enqueue(LicenseAuditEvent e) => _channel.Writer.TryWrite(e);

    public ChannelReader<LicenseAuditEvent> Reader => _channel.Reader;
}

public sealed class LicenseAuditWriter(LicenseAuditQueue queue, IServiceScopeFactory scopes, ILogger<LicenseAuditWriter> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var e in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
                var audit = scope.ServiceProvider.GetRequiredService<AuditWriter>();
                await db.InWriteTransactionAsync(async () =>
                {
                    await audit.AppendAsync(e.Action, "license", null, null, e.After, ct: stoppingToken);
                    return 0;
                }, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Could not write the licence audit entry {Action}", e.Action);
            }
        }
    }
}
