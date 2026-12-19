using Beskar.FeatureFlags.Generator.Helpers.Memory;

namespace Beskar.FeatureFlags.Generator.Models;

internal readonly record struct FlagSetSpec(
   string? Namespace,
   SequenceArray<ContainingTypeSpec> ContainingTypes,
   string TypeName,
   string TypeKeyword,
   string Accessibility,
   string Modifiers,
   string HintName,
   string FlagNamespace,
   bool HasEvaluatorConstructor,
   bool HasEvaluatorField,
   string? PrimaryConstructorEvaluatorParameterName,
   SequenceArray<FlagMemberSpec> Members);
