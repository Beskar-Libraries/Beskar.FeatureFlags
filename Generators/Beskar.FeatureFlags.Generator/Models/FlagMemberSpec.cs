using Beskar.FeatureFlags.Generator.Helpers.Memory;

namespace Beskar.FeatureFlags.Generator.Models;

internal readonly record struct FlagMemberSpec(
   string MethodName,
   string FullKey,
   string Accessibility,
   FlagValueTypeKind ValueTypeKind,
   string ReturnTypeFullName,
   string DefaultLiteral,
   bool DefaultIsStaticReadonly,
   string DefaultFlagValueExpression,
   bool HasContextParameter,
   string? ContextParameterName,
   bool ContextParameterIsNullable,
   bool ContextParameterHasDefault,
   bool IsLiveConfig,
   bool HasMinValue,
   double MinValue,
   bool HasMaxValue,
   double MaxValue,
   string? Description,
   string? Category,
   string BucketAttribute,
   SequenceArray<string> Tags,
   SequenceArray<EnumMemberSpec> EnumMembers);
