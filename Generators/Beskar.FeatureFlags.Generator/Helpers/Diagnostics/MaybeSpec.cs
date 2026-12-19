using Beskar.FeatureFlags.Generator.Helpers.Memory;

namespace Beskar.FeatureFlags.Generator.Helpers.Diagnostics;

internal readonly record struct MaybeSpec<T>(
   bool HasValue,
   T Value,
   SequenceArray<DiagnosticSpec> Diagnostics);
