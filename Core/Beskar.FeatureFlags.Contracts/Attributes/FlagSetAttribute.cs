namespace Beskar.FeatureFlags.Contracts.Attributes;

/// <summary>
/// Marks a partial type as a compile-time generated strongly-typed feature flag and live configuration container.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
public sealed class FlagSetAttribute : Attribute
{
   /// <summary>Optional key prefix prepended to every member key using a dot separator.</summary>
   public string? Prefix { get; init; }

   /// <summary>Logical namespace grouping flags in stores and cluster sync topics.</summary>
   public string Namespace { get; init; } = "default";
}
