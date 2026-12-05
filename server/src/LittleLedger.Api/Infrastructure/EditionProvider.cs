using LittleLedger.Core.Domain;

namespace LittleLedger.Api.Infrastructure;

/// <summary>Current licensed edition. Without a valid licence the product runs as the trial.</summary>
public interface IEditionProvider
{
    Task<Edition> GetCurrentEditionAsync(CancellationToken ct = default);
}

/// <summary>
/// Licence verification (Ed25519) arrives in T2; until then every installation is the
/// trial edition, which is the conservative default.
/// </summary>
public sealed class TrialEditionProvider : IEditionProvider
{
    public Task<Edition> GetCurrentEditionAsync(CancellationToken ct = default) => Task.FromResult(Edition.Trial);
}
