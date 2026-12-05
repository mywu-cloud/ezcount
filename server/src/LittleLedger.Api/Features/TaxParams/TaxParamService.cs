using LittleLedger.Api.Infrastructure;
using LittleLedger.Core.TaxParams;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.TaxParams;

/// <summary>Public keys whose update packages are accepted. Tests replace this registration.</summary>
public interface ITaxParamTrust
{
    IReadOnlyDictionary<string, byte[]> Keys { get; }
}

public sealed class ProductionTaxParamTrust : ITaxParamTrust
{
    public IReadOnlyDictionary<string, byte[]> Keys => TaxParamSigningKeys.Production;
}

public sealed record InstallResult(string PackageId, int Added, int Updated, int Closed);

/// <summary>
/// tax_params by effective date (CLAUDE.md rule 7: never hard-code regulated numbers).
/// Built-in parameters are installed at start-up; signed packages add or correct rows.
/// </summary>
public sealed class TaxParamService(SystemDbContext db, AuditWriter audit, ITaxParamTrust trust, TimeProvider clock)
{
    public async Task<TaxParam?> FindAsync(string key, DateOnly date, CancellationToken ct = default)
    {
        var rows = await db.TaxParams.AsNoTracking().Where(p => p.Key == key).ToListAsync(ct);
        return TaxParamTimeline.Find(rows.Select(ToParam), key, date);
    }

    /// <summary>For calculations: a missing value is a setup error, never silently zero.</summary>
    public async Task<decimal> GetDecimalAsync(string key, DateOnly date, CancellationToken ct = default) =>
        (await FindAsync(key, date, ct) ?? throw MissingParam(key, date)).AsDecimal();

    public static ApiException MissingParam(string key, DateOnly date) =>
        new(StatusCodes.Status422UnprocessableEntity, "TAX_PARAM_MISSING", "缺少法規參數",
            $"找不到 {date:yyyy-MM-dd} 適用的法規參數「{key}」。請更新法規參數後再試。");

    /// <summary>Installs the parameters shipped with this version once (idempotent).</summary>
    public async Task EnsureBuiltInAsync(CancellationToken ct = default)
    {
        if (await db.TaxParamPackages.AnyAsync(p => p.PackageId == BuiltInTaxParams.PackageId, ct)) return;
        await InstallAsync(BuiltInTaxParams.PackageId, BuiltInTaxParams.IssuedAt, "程式內建參數", "builtin", BuiltInTaxParams.All, null, ct);
    }

    public async Task<InstallResult> ImportAsync(byte[] file, Guid userId, CancellationToken ct)
    {
        TaxParamPackage package;
        try { package = TaxParamPackage.Open(file, trust.Keys); }
        catch (TaxParamPackageException e)
        {
            throw new ApiException(StatusCodes.Status400BadRequest, e.Code, "無法匯入更新包", e.Message);
        }
        if (await db.TaxParamPackages.AnyAsync(p => p.PackageId == package.PackageId, ct))
            throw new ApiException(StatusCodes.Status409Conflict, "TAX_PACKAGE_ALREADY_INSTALLED", "更新包已安裝",
                $"更新包 {package.PackageId} 先前已經匯入，不需要再匯入一次。");
        return await InstallAsync(package.PackageId, package.IssuedAt, package.Description, "import", package.Params, userId, ct);
    }

    private async Task<InstallResult> InstallAsync(
        string packageId, DateTimeOffset issuedAt, string description, string origin, IReadOnlyList<TaxParam> incoming, Guid? userId, CancellationToken ct) =>
        await db.InWriteTransactionAsync(async () =>
        {
            var keys = incoming.Select(p => p.Key).Distinct().ToList();
            var existingRows = await db.TaxParams.Where(p => keys.Contains(p.Key)).ToListAsync(ct);
            IReadOnlyList<MergedTaxParam> changes;
            try { changes = TaxParamTimeline.Merge(existingRows.Select(ToParam).ToList(), incoming); }
            catch (TaxParamConflictException e)
            {
                throw new ApiException(StatusCodes.Status400BadRequest, "TAX_PARAMS_OVERLAP", "法規參數期間衝突", e.Message);
            }

            foreach (var change in changes)
            {
                var p = change.Param;
                var row = existingRows.FirstOrDefault(r => r.Key == p.Key && r.EffectiveFrom == p.EffectiveFrom);
                if (row is null)
                {
                    db.TaxParams.Add(new TaxParamRow
                    {
                        Id = Guid.CreateVersion7(), Key = p.Key, Value = p.Value, EffectiveFrom = p.EffectiveFrom,
                        EffectiveTo = p.EffectiveTo, Source = p.Source, PackageId = packageId,
                    });
                }
                else
                {
                    row.Value = p.Value;
                    row.EffectiveTo = p.EffectiveTo;
                    row.Source = p.Source;
                    row.PackageId = packageId;
                }
            }
            db.TaxParamPackages.Add(new TaxParamPackageRecord
            {
                PackageId = packageId, IssuedAt = issuedAt, InstalledAt = clock.GetUtcNow(), InstalledBy = userId,
                Origin = origin, Description = description.Length > 200 ? description[..200] : description, ParamCount = incoming.Count,
            });
            await db.SaveChangesAsync(ct);

            await audit.AppendAsync("import", "tax_params", packageId, null, new
            {
                origin,
                changes = changes.Select(c => new
                {
                    change = c.Change.ToString().ToLowerInvariant(),
                    c.Param.Key,
                    c.Param.EffectiveFrom,
                    c.Param.EffectiveTo,
                    before = c.Before?.Value,
                    after = c.Param.Value,
                }),
            }, userId: userId, ct: ct);

            return new InstallResult(packageId,
                changes.Count(c => c.Change == TaxParamChange.Added),
                changes.Count(c => c.Change == TaxParamChange.Updated),
                changes.Count(c => c.Change == TaxParamChange.Closed));
        }, ct);

    internal static TaxParam ToParam(TaxParamRow r) => new(r.Key, r.Value, r.EffectiveFrom, r.EffectiveTo, r.Source);
}
