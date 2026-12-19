using Beskar.FeatureFlags.Contracts.Enums;

namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Compile-time flag or live configuration metadata descriptor emitted by the source generator.
/// </summary>
public sealed class FlagDescriptor
{
   /// <summary>Unique flag key.</summary>
   public required string Key { get; init; }

   /// <summary>Logical flag namespace.</summary>
   public string Namespace { get; init; } = "default";

   /// <summary>Expected runtime value kind.</summary>
   public required FlagValueKind ValueKind { get; init; }

   /// <summary>Default fallback value defined in code.</summary>
   public required FlagValue DefaultValue { get; init; }

   /// <summary>Whether this entry was declared via <c>[LiveConfig]</c> rather than <c>[FeatureFlag]</c>.</summary>
   public bool IsLiveConfig { get; init; }

   /// <summary>Optional human-readable description.</summary>
   public string? Description { get; init; }

   /// <summary>Optional logical category.</summary>
   public string? Category { get; init; }

   /// <summary>Default context attribute used for bucketing.</summary>
   public string BucketAttribute { get; init; } = "userId";

   /// <summary>Optional organizational tags.</summary>
   public IReadOnlyList<string> Tags { get; init; } = [];

   /// <summary>Converts this descriptor into a default seed <see cref="FlagDefinition"/>.</summary>
   public FlagDefinition ToDefaultDefinition()
   {
      if (ValueKind == FlagValueKind.Boolean && !IsLiveConfig)
      {
         var enabledByDefault = DefaultValue.TryGetBoolean(out var b) && b;

         return new()
         {
            Key = Key,
            Namespace = Namespace,
            ValueKind = FlagValueKind.Boolean,
            Enabled = enabledByDefault,
            KillSwitchValue = FlagValue.False,
            OffValue = FlagValue.False,
            FallthroughValue = FlagValue.True,
            BucketAttribute = BucketAttribute,
            Description = Description,
            Tags = Tags
         };
      }

      return new()
      {
         Key = Key,
         Namespace = Namespace,
         ValueKind = ValueKind,
         Enabled = true,
         KillSwitchValue = DefaultValue,
         OffValue = DefaultValue,
         FallthroughValue = DefaultValue,
         BucketAttribute = BucketAttribute,
         Description = Description,
         Tags = Tags
      };
   }
}
