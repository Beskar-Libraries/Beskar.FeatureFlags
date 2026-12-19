using Beskar.FeatureFlags.Generator.Helpers.Memory;

namespace Beskar.FeatureFlags.Generator.Helpers.Diagnostics;

internal readonly record struct DiagnosticSpec(
   string DiagnosticId,
   SequenceArray<string> Arguments,
   LocationSpec? Location = null);
