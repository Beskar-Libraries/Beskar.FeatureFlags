using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Benchmarks;

[FlagSet(Prefix = "efbench", Namespace = "prod")]
public sealed partial class EfBenchFlags
{
   [FeatureFlag("express", DefaultValue = true)]
   public partial bool Express(FlagContext? context = null);

   [LiveConfig("fee-rate", DefaultValue = "0.025", MinValue = 0, MaxValue = 1)]
   public partial decimal FeeRate(FlagContext? context = null);
}
