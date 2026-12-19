namespace Beskar.FeatureFlags.Contracts.Attributes;

/// <summary>
/// Declares a strongly-typed feature flag method inside a <see cref="FlagSetAttribute"/> partial container.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
public sealed class FeatureFlagAttribute : Attribute
{
   /// <summary>Initializes a new feature flag declaration with the specified key.</summary>
   public FeatureFlagAttribute(string key)
   {
      Key = key;
   }

   /// <summary>Unique flag key (combined with the enclosing <see cref="FlagSetAttribute.Prefix"/> when set).</summary>
   public string Key { get; }

   /// <summary>Fallback value served when the flag is absent, disabled, or killed.</summary>
   public object? DefaultValue { get; init; }

   /// <summary>Concise human-readable description recorded in flag descriptors.</summary>
   public string? Description { get; init; }

   /// <summary>Optional logical category for organization and observability.</summary>
   public string? Category { get; init; }

   /// <summary>Default context attribute used for deterministic percentage rollouts (defaults to <c>userId</c>).</summary>
   public string BucketAttribute { get; init; } = "userId";

   /// <summary>Optional tags attached to the flag descriptor.</summary>
   public string[]? Tags { get; init; }
}
