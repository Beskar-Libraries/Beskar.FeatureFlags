using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Generator.Tests.Fixtures;

public static partial class NestedFlagHost
{
   [FlagSet(Prefix = "nested", Namespace = "inner")]
   public sealed partial class InnerFlags
   {
      [FeatureFlag("beta", DefaultValue = false)]
      public partial bool IsBeta(FlagContext? context = null);

      [LiveConfig("delay-ms", DefaultValue = 2500)]
      public partial TimeSpan DelayFromIntMs();

      [LiveConfig("fee-from-double", DefaultValue = 0.05d)]
      public partial decimal FeeFromDouble();

      [LiveConfig("alias-mode", DefaultValue = AliasEnum.Primary)]
      public partial AliasEnum Mode();
   }
}
