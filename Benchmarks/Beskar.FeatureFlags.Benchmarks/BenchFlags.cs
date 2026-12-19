using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Benchmarks;

[FlagSet(Prefix = "bench", Namespace = "prod")]
public sealed partial class BenchFlags
{
   [FeatureFlag("fast-bool", DefaultValue = false)]
   public partial bool FastBool(FlagContext? context = null);

   [LiveConfig("fee-rate", DefaultValue = "0.025", MinValue = 0.0, MaxValue = 1.0)]
   public partial decimal FeeRate(FlagContext? context = null);

   [LiveConfig("timeout", DefaultValue = "00:00:05", MinValue = 500, MaxValue = 30000)]
   public partial TimeSpan Timeout(FlagContext? context = null);

   [LiveConfig("tier", DefaultValue = BenchTier.Standard)]
   public partial BenchTier Tier(FlagContext? context = null);

   [LiveConfig("rate-limit", DefaultValue = "{\"RequestsPerSecond\":250,\"Strategy\":\"token-bucket\"}", IsJson = true)]
   public partial string RateLimitJson(FlagContext? context = null);
}
