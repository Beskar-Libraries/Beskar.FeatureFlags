using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Tests.Fixtures;

public sealed class ManualDiFlagSet : IFlagSet<ManualDiFlagSet>
{
   private readonly IFlagEvaluator _evaluator;

   public ManualDiFlagSet(IFlagEvaluator evaluator)
   {
      _evaluator = evaluator;
   }

   public static IFlagCatalog Catalog => ManualDiFlagCatalog.Instance;

   public static ManualDiFlagSet Create(IFlagEvaluator evaluator)
      => new(evaluator);

   public bool IsEnabled(FlagContext? context = null)
      => _evaluator.EvaluateBool("di.enabled", false, context).Value;
}
