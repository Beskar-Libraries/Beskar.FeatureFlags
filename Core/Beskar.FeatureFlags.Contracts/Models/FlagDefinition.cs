using Beskar.FeatureFlags.Contracts.Enums;

namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Immutable, versioned feature flag or live configuration definition stored in a snapshot.
/// </summary>
public sealed class FlagDefinition
{
   /// <summary>Unique machine-readable flag key (for example, <c>checkout.express-pay</c>).</summary>
   public required string Key { get; init; }

   /// <summary>Logical namespace separating flag domains and cluster sync topics.</summary>
   public string Namespace { get; init; } = "default";

   /// <summary>Value kind expected for this flag.</summary>
   public required FlagValueKind ValueKind { get; init; }

   /// <summary>Whether the flag is currently enabled for rule and fallthrough evaluation.</summary>
   public bool Enabled { get; init; } = true;

   /// <summary>Whether the instant per-flag emergency kill switch is engaged.</summary>
   public bool KillSwitchActive { get; init; }

   /// <summary>Safe fallback value served immediately when <see cref="KillSwitchActive"/> is <c>true</c>.</summary>
   public FlagValue KillSwitchValue { get; init; }

   /// <summary>Value served when the flag is disabled, outside schedule, or prerequisites fail.</summary>
   public FlagValue OffValue { get; init; }

   /// <summary>Value served when enabled and no targeting rule overrides the outcome.</summary>
   public FlagValue FallthroughValue { get; init; }

   /// <summary>Optional variant label for the fallthrough value.</summary>
   public string? FallthroughVariantKey { get; init; }

   /// <summary>
   /// Optional deterministic fallthrough percentage rollout in basis points (0..10000 where 10000 = 100%).
   /// Subjects inside the bucket receive <see cref="FallthroughValue"/>; subjects outside receive <see cref="OffValue"/>.
   /// </summary>
   public int? FallthroughRolloutBasisPoints { get; init; }

   /// <summary>Optional multivariate weighted variants distributed on fallthrough.</summary>
   public IReadOnlyList<FlagVariantWeight>? FallthroughVariants { get; init; }

   /// <summary>Default context attribute used for deterministic bucketing (defaults to <c>userId</c>).</summary>
   public string BucketAttribute { get; init; } = "userId";

   /// <summary>Optional bucketing salt overriding the flag key for coordinated or re-randomized rollouts.</summary>
   public string? BucketingSalt { get; init; }

   /// <summary>Ordered targeting rules evaluated top-to-bottom.</summary>
   public IReadOnlyList<FlagRule> Rules { get; init; } = [];

   /// <summary>Prerequisite flags that must match before this flag evaluates.</summary>
   public IReadOnlyList<FlagPrerequisite> Prerequisites { get; init; } = [];

   /// <summary>Optional UTC schedule window restricting when this flag is active.</summary>
   public FlagScheduleWindow? Schedule { get; init; }

   /// <summary>Optional human-readable description.</summary>
   public string? Description { get; init; }

   /// <summary>Optional organizational tags.</summary>
   public IReadOnlyList<string> Tags { get; init; } = [];

   /// <summary>Monotonically increasing definition version for optimistic concurrency and cluster convergence.</summary>
   public long Version { get; init; } = 1;

   /// <summary>UTC timestamp of the last modification.</summary>
   public DateTimeOffset UpdatedAtUtc { get; init; }

   /// <summary>Identifier of the actor or system that last modified this definition.</summary>
   public string? UpdatedBy { get; init; }

   /// <summary>
   /// Whether this flag evaluates directly to <see cref="FallthroughValue"/> without inspecting schedule, prerequisites, rules, or rollout buckets.
   /// </summary>
   public bool IsFastFallthrough =>
      !KillSwitchActive
      && Enabled
      && !Schedule.HasValue
      && Prerequisites.Count == 0
      && Rules.Count == 0
      && !FallthroughRolloutBasisPoints.HasValue
      && (FallthroughVariants is null || FallthroughVariants.Count == 0);

   /// <summary>Creates a simple boolean flag definition.</summary>
   public static FlagDefinition CreateBoolean(
      string key,
      bool enabled,
      string @namespace = "default",
      string bucketAttribute = "userId",
      string? description = null)
      => new()
      {
         Key = key,
         Namespace = @namespace,
         ValueKind = FlagValueKind.Boolean,
         Enabled = enabled,
         KillSwitchValue = FlagValue.False,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         BucketAttribute = bucketAttribute,
         Description = description
      };

   /// <summary>Creates a typed live configuration flag definition.</summary>
   public static FlagDefinition CreateValue(
      string key,
      FlagValue value,
      FlagValue? safeOffValue = null,
      string @namespace = "default",
      string bucketAttribute = "tenantId",
      string? description = null)
      => new()
      {
         Key = key,
         Namespace = @namespace,
         ValueKind = value.Kind,
         Enabled = true,
         KillSwitchValue = safeOffValue ?? value,
         OffValue = safeOffValue ?? value,
         FallthroughValue = value,
         BucketAttribute = bucketAttribute,
         Description = description
      };

   /// <summary>Returns a copy with the specified version and audit stamp.</summary>
   public FlagDefinition WithStamp(long version, DateTimeOffset updatedAtUtc, string? updatedBy)
      => new()
      {
         Key = Key,
         Namespace = Namespace,
         ValueKind = ValueKind,
         Enabled = Enabled,
         KillSwitchActive = KillSwitchActive,
         KillSwitchValue = KillSwitchValue,
         OffValue = OffValue,
         FallthroughValue = FallthroughValue,
         FallthroughVariantKey = FallthroughVariantKey,
         FallthroughRolloutBasisPoints = FallthroughRolloutBasisPoints,
         FallthroughVariants = FallthroughVariants,
         BucketAttribute = BucketAttribute,
         BucketingSalt = BucketingSalt,
         Rules = Rules,
         Prerequisites = Prerequisites,
         Schedule = Schedule,
         Description = Description,
         Tags = Tags,
         Version = version,
         UpdatedAtUtc = updatedAtUtc,
         UpdatedBy = updatedBy
      };

   /// <summary>Returns a copy with the per-flag kill switch toggled.</summary>
   public FlagDefinition WithKillSwitch(bool active, FlagValue? killSwitchValue = null)
      => new()
      {
         Key = Key,
         Namespace = Namespace,
         ValueKind = ValueKind,
         Enabled = Enabled,
         KillSwitchActive = active,
         KillSwitchValue = killSwitchValue ?? KillSwitchValue,
         OffValue = OffValue,
         FallthroughValue = FallthroughValue,
         FallthroughVariantKey = FallthroughVariantKey,
         FallthroughRolloutBasisPoints = FallthroughRolloutBasisPoints,
         FallthroughVariants = FallthroughVariants,
         BucketAttribute = BucketAttribute,
         BucketingSalt = BucketingSalt,
         Rules = Rules,
         Prerequisites = Prerequisites,
         Schedule = Schedule,
         Description = Description,
         Tags = Tags,
         Version = Version,
         UpdatedAtUtc = UpdatedAtUtc,
         UpdatedBy = UpdatedBy
      };

   /// <summary>Returns a copy with an updated fallthrough rollout percentage (0..100).</summary>
   public FlagDefinition WithRolloutPercentage(double percentage, string? bucketAttribute = null)
   {
      var clamped = Math.Clamp(percentage, 0d, 100d);
      var basisPoints = (int)Math.Round(clamped * 100d, MidpointRounding.AwayFromZero);

      return new()
      {
         Key = Key,
         Namespace = Namespace,
         ValueKind = ValueKind,
         Enabled = basisPoints > 0,
         KillSwitchActive = KillSwitchActive,
         KillSwitchValue = KillSwitchValue,
         OffValue = OffValue,
         FallthroughValue = FallthroughValue,
         FallthroughVariantKey = FallthroughVariantKey,
         FallthroughRolloutBasisPoints = basisPoints,
         FallthroughVariants = null,
         BucketAttribute = bucketAttribute ?? BucketAttribute,
         BucketingSalt = BucketingSalt,
         Rules = Rules,
         Prerequisites = Prerequisites,
         Schedule = Schedule,
         Description = Description,
         Tags = Tags,
         Version = Version,
         UpdatedAtUtc = UpdatedAtUtc,
         UpdatedBy = UpdatedBy
      };
   }

   /// <summary>Returns a copy with an updated enabled state, optionally clearing any active fallthrough rollout or variant split.</summary>
   public FlagDefinition WithEnabled(bool enabled, bool clearFallthroughRollout = false)
      => new()
      {
         Key = Key,
         Namespace = Namespace,
         ValueKind = ValueKind,
         Enabled = enabled,
         KillSwitchActive = KillSwitchActive,
         KillSwitchValue = KillSwitchValue,
         OffValue = OffValue,
         FallthroughValue = FallthroughValue,
         FallthroughVariantKey = FallthroughVariantKey,
         FallthroughRolloutBasisPoints = clearFallthroughRollout ? null : FallthroughRolloutBasisPoints,
         FallthroughVariants = clearFallthroughRollout ? null : FallthroughVariants,
         BucketAttribute = BucketAttribute,
         BucketingSalt = BucketingSalt,
         Rules = Rules,
         Prerequisites = Prerequisites,
         Schedule = Schedule,
         Description = Description,
         Tags = Tags,
         Version = Version,
         UpdatedAtUtc = UpdatedAtUtc,
         UpdatedBy = UpdatedBy
      };

   /// <summary>Returns a copy with replaced targeting rules.</summary>
   public FlagDefinition WithRules(IReadOnlyList<FlagRule> rules)
      => new()
      {
         Key = Key,
         Namespace = Namespace,
         ValueKind = ValueKind,
         Enabled = Enabled,
         KillSwitchActive = KillSwitchActive,
         KillSwitchValue = KillSwitchValue,
         OffValue = OffValue,
         FallthroughValue = FallthroughValue,
         FallthroughVariantKey = FallthroughVariantKey,
         FallthroughRolloutBasisPoints = FallthroughRolloutBasisPoints,
         FallthroughVariants = FallthroughVariants,
         BucketAttribute = BucketAttribute,
         BucketingSalt = BucketingSalt,
         Rules = rules,
         Prerequisites = Prerequisites,
         Schedule = Schedule,
         Description = Description,
         Tags = Tags,
         Version = Version,
         UpdatedAtUtc = UpdatedAtUtc,
         UpdatedBy = UpdatedBy
      };

   /// <summary>Returns a copy with updated fallthrough value and enabled flag.</summary>
   public FlagDefinition WithFallthroughValue(FlagValue value, bool enabled = true)
      => new()
      {
         Key = Key,
         Namespace = Namespace,
         ValueKind = value.Kind,
         Enabled = enabled,
         KillSwitchActive = KillSwitchActive,
         KillSwitchValue = KillSwitchValue,
         OffValue = OffValue,
         FallthroughValue = value,
         FallthroughVariantKey = FallthroughVariantKey,
         FallthroughRolloutBasisPoints = null,
         FallthroughVariants = null,
         BucketAttribute = BucketAttribute,
         BucketingSalt = BucketingSalt,
         Rules = Rules,
         Prerequisites = Prerequisites,
         Schedule = Schedule,
         Description = Description,
         Tags = Tags,
         Version = Version,
         UpdatedAtUtc = UpdatedAtUtc,
         UpdatedBy = UpdatedBy
      };
}
