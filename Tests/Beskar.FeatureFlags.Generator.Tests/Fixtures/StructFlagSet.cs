using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Interfaces;

namespace Beskar.FeatureFlags.Generator.Tests.Fixtures;

[FlagSet(Prefix = "structset")]
public readonly partial struct StructFlagSet
{
   private readonly IFlagEvaluator _evaluator;

   public StructFlagSet(IFlagEvaluator evaluator)
   {
      _evaluator = evaluator;
   }

   [FeatureFlag("enabled")]
   public partial bool IsEnabled();

   [LiveConfig("count")]
   public partial int Count();
}
