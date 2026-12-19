using Beskar.FeatureFlags.Contracts.Enums;

namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Allocation-free evaluation outcome carrying the resolved value alongside rule, variant, version, and reason metadata.
/// </summary>
public readonly record struct FlagEvaluation<T>(
   string FlagKey,
   T Value,
   FlagEvaluationReason Reason,
   string? VariantKey = null,
   string? RuleId = null,
   long FlagVersion = 0)
{
   /// <summary>Whether the outcome was forced by either a per-flag or global emergency kill switch.</summary>
   public bool IsKillSwitch => Reason is FlagEvaluationReason.KillSwitch or FlagEvaluationReason.GlobalKillSwitch;
}
