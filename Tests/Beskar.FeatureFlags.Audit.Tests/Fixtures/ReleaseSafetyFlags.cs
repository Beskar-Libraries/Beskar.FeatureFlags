using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Audit.Tests.Fixtures;

[FlagSet(Prefix = "release", Namespace = "prod")]
public sealed partial class ReleaseSafetyFlags
{
   [FeatureFlag("express-checkout", DefaultValue = true)]
   public partial bool IsExpressCheckoutEnabled(FlagContext? context = null);

   [LiveConfig("sampling-ratio", DefaultValue = 0.5d, MinValue = 0.0d, MaxValue = 1.0d)]
   public partial double SamplingRatio(FlagContext? context = null);
}
