using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Interfaces;

/// <summary>
/// Observer invoked whenever a flag definition or kill switch state changes in a mutable store.
/// </summary>
public interface IFlagChangeObserver
{
   /// <summary>Handles a flag change notification (for example, auditing, cluster broadcast, or cache invalidation).</summary>
   public ValueTask OnFlagChangedAsync(FlagChangeEvent change, CancellationToken ct = default);
}
