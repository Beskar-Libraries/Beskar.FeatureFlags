namespace Beskar.FeatureFlags.Contracts.Attributes;

/// <summary>
/// Declares a strongly-typed live configuration method inside a <see cref="FlagSetAttribute"/> partial container.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
public sealed class LiveConfigAttribute : Attribute
{
   /// <summary>Initializes a new live configuration entry with the specified key.</summary>
   public LiveConfigAttribute(string key)
   {
      Key = key;
   }

   /// <summary>Unique configuration key (combined with the enclosing <see cref="FlagSetAttribute.Prefix"/> when set).</summary>
   public string Key { get; }

   /// <summary>Default configuration value when not overridden in the store.</summary>
   public object? DefaultValue { get; init; }

   /// <summary>Optional inclusive lower clamp bound for numeric live config values.</summary>
   public double MinValue { get; init; } = double.NaN;

   /// <summary>Optional inclusive upper clamp bound for numeric live config values.</summary>
   public double MaxValue { get; init; } = double.NaN;

   /// <summary>Concise human-readable description recorded in flag descriptors.</summary>
   public string? Description { get; init; }

   /// <summary>Optional logical category for organization and observability.</summary>
   public string? Category { get; init; }

   /// <summary>Default context attribute used when targeted rollouts apply to this config value.</summary>
   public string BucketAttribute { get; init; } = "tenantId";

   /// <summary>Optional tags attached to the config descriptor.</summary>
   public string[]? Tags { get; init; }

   /// <summary>When <c>true</c> on a <see cref="string"/> config method, evaluates and stores the value as <c>FlagValueKind.Json</c>.</summary>
   public bool IsJson { get; init; }
}
