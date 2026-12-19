using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Interfaces;

/// <summary>
/// Mutable flag store supporting atomic flag updates, rollouts, kill switches, and snapshot replacement.
/// </summary>
public interface IMutableFlagStore : IFlagStore
{
   /// <summary>Creates or updates a flag definition and notifies observers.</summary>
   public ValueTask<FlagDefinition> SetAsync(
      FlagDefinition definition,
      FlagMutationContext mutation = default,
      CancellationToken ct = default);

   /// <summary>Removes a flag definition by key and notifies observers if it existed.</summary>
   public ValueTask<bool> RemoveAsync(
      string flagKey,
      FlagMutationContext mutation = default,
      CancellationToken ct = default);

   /// <summary>Activates or clears the instant per-flag kill switch.</summary>
   public ValueTask<FlagDefinition?> SetKillSwitchAsync(
      string flagKey,
      bool active,
      FlagValue? killSwitchValue = null,
      FlagMutationContext mutation = default,
      CancellationToken ct = default);

   /// <summary>Activates or clears the global emergency kill switch across all flags.</summary>
   public ValueTask SetGlobalKillSwitchAsync(
      bool active,
      FlagMutationContext mutation = default,
      CancellationToken ct = default);

   /// <summary>Updates a flag's fallthrough deterministic rollout percentage (0..100).</summary>
   public ValueTask<FlagDefinition?> SetPercentageRolloutAsync(
      string flagKey,
      double percentage,
      string? bucketAttribute = null,
      FlagMutationContext mutation = default,
      CancellationToken ct = default);

   /// <summary>Atomically replaces all stored definitions and optional global kill-switch state.</summary>
   public ValueTask ReplaceAllAsync(
      IEnumerable<FlagDefinition> definitions,
      bool? globalKillSwitchActive = null,
      FlagMutationContext mutation = default,
      CancellationToken ct = default);
}
