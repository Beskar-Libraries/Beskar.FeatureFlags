using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Generator.Tests.Fixtures;

[FlagSet(Prefix = "ctor", Namespace = "runtime")]
public sealed partial class PrimaryConstructorFlagSet(IFlagEvaluator evaluator)
{
   [FeatureFlag("enabled-by-default", DefaultValue = true)]
   public partial bool IsEnabledByDefault(FlagContext? context = null);

   [LiveConfig("mask", DefaultValue = UnsignedFlagEnum.All)]
   public partial UnsignedFlagEnum Mask(FlagContext? context = null);
}
