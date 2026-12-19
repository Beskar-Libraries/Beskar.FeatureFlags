using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Example.Mqtt;

[FlagSet(Prefix = "edge", Namespace = "cluster")]
public sealed partial class EdgeClusterFlags
{
   [FeatureFlag("ai-routing", DefaultValue = false, Description = "Enables edge AI traffic routing")]
   public partial bool IsAiRoutingEnabled(FlagContext? context = null);

   [LiveConfig("circuit-break-duration", DefaultValue = "00:00:30", MinValue = 1000, MaxValue = 120000)]
   public partial TimeSpan CircuitBreakDuration(FlagContext? context = null);
}
