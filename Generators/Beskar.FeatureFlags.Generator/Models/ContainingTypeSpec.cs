namespace Beskar.FeatureFlags.Generator.Models;

internal readonly record struct ContainingTypeSpec(
   string Accessibility,
   string Modifiers,
   string TypeKeyword,
   string TypeName);
