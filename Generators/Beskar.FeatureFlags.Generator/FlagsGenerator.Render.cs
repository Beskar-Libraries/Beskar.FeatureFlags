using Beskar.FeatureFlags.Generator.Helpers.Diagnostics;
using Beskar.FeatureFlags.Generator.Models;
using Beskar.FeatureFlags.Generator.Rendering;
using Microsoft.CodeAnalysis;

namespace Beskar.FeatureFlags.Generator;

public sealed partial class FlagsGenerator
{
   private static void RenderFlagSet(SourceProductionContext context, MaybeSpec<FlagSetSpec> maybeSpec)
   {
      context.DispatchDiagnostics(DiagnosticsMap, maybeSpec);

      if (!maybeSpec.HasValue)
      {
         return;
      }

      var spec = maybeSpec.Value;
      var renderer = new FlagSetRenderer(context, spec);

      renderer.Render(spec.HintName);
   }
}
