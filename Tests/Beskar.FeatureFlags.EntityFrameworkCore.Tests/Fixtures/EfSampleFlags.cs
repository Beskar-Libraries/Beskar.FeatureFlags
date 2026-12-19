using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Tests.Fixtures;

[FlagSet(Prefix = "ef", Namespace = "db")]
public sealed partial class EfSampleFlags
{
   [FeatureFlag("express", DefaultValue = false)]
   public partial bool Express(FlagContext? context = null);

   [LiveConfig("fee-rate", DefaultValue = "0.025", MinValue = 0, MaxValue = 1)]
   public partial decimal FeeRate(FlagContext? context = null);

   [LiveConfig("timeout", DefaultValue = "00:00:10")]
   public partial TimeSpan Timeout(FlagContext? context = null);
}
