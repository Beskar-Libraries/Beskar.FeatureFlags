namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Ordered targeting rule evaluated against a <see cref="FlagContext"/>. All conditions must match (logical AND).
/// </summary>
public sealed class FlagRule
{
   /// <summary>Stable identifier for this rule reported in <see cref="FlagEvaluation{T}.RuleId"/>.</summary>
   public required string Id { get; init; }

   /// <summary>Optional human-readable description of the targeting rule.</summary>
   public string? Description { get; init; }

   /// <summary>Predicates that must all evaluate to true for this rule to match.</summary>
   public IReadOnlyList<FlagCondition> Conditions { get; init; } = [];

   /// <summary>Value served when the rule matches (and passes any optional <see cref="RolloutBasisPoints"/> gate).</summary>
   public FlagValue ServeValue { get; init; }

   /// <summary>Optional variant label attributed when this rule serves <see cref="ServeValue"/>.</summary>
   public string? VariantKey { get; init; }

   /// <summary>
   /// Optional deterministic rollout percentage in basis points (0..10000, where 10000 = 100%).
   /// When <c>null</c> and <see cref="RolloutVariants"/> is empty, matching serves <see cref="ServeValue"/> unconditionally.
   /// </summary>
   public int? RolloutBasisPoints { get; init; }

   /// <summary>Optional multivariate weighted variants distributed deterministically across matching subjects.</summary>
   public IReadOnlyList<FlagVariantWeight>? RolloutVariants { get; init; }

   /// <summary>Optional override context attribute used for deterministic bucketing within this rule.</summary>
   public string? BucketAttribute { get; init; }
}
