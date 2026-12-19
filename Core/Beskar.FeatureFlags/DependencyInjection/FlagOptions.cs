using Beskar.FeatureFlags.Contracts.Enums;

namespace Beskar.FeatureFlags.DependencyInjection;

/// <summary>
/// Top-level options controlling default <c>Beskar.FeatureFlags</c> engine behavior.
/// </summary>
public sealed class FlagOptions
{
   /// <summary>Default namespace used when creating flags without an explicit namespace.</summary>
   public string DefaultNamespace { get; set; } = "default";

   /// <summary>Built-in deterministic rollout bucketing algorithm.</summary>
   public FlagRolloutAlgorithm BucketerAlgorithm { get; set; } = FlagRolloutAlgorithm.MurmurFnv32;

   /// <summary>Whether OpenTelemetry and atomic evaluation metrics are enabled.</summary>
   public bool EnableMetrics { get; set; } = true;
}
