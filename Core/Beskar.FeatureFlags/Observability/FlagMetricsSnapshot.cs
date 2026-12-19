namespace Beskar.FeatureFlags.Observability;

/// <summary>
/// Point-in-time snapshot of atomic evaluation and mutation counters.
/// </summary>
public readonly record struct FlagMetricsSnapshot(
   long TotalEvaluations,
   long RuleMatches,
   long RolloutEvaluations,
   long KillSwitchHits,
   long MissingFlags,
   long Mutations);
