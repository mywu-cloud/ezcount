using LittleLedger.Core.Domain;
using LittleLedger.Core.Licensing;

namespace LittleLedger.Api.Infrastructure;

/// <summary>Current licensed edition. Without a valid licence the product runs as the trial.</summary>
public interface IEditionProvider
{
    Task<Edition> GetCurrentEditionAsync(CancellationToken ct = default);

    /// <summary>Seats and books of the licence; not limited by default (the trial has its own limits).</summary>
    Task<LicenseLimits> GetLimitsAsync(CancellationToken ct = default) => Task.FromResult(LicenseLimits.None);
}
