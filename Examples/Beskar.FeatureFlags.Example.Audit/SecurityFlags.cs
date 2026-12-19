using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Example.Audit;

[FlagSet(Prefix = "security", Namespace = "prod")]
public sealed partial class SecurityFlags
{
   [FeatureFlag("adaptive-mfa", DefaultValue = false, Description = "Risk-based adaptive MFA")]
   public partial bool IsAdaptiveMfaEnabled(FlagContext? context = null);

   [LiveConfig("session-ttl", DefaultValue = "00:30:00", MinValue = 60000, MaxValue = 86400000)]
   public partial TimeSpan SessionTtl(FlagContext? context = null);
}
