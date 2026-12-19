using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Example.EntityFrameworkCore;

[FlagSet(Prefix = "billing", Namespace = "prod")]
public sealed partial class BillingFlags
{
   [FeatureFlag("instant-payouts", DefaultValue = false, Description = "Instant merchant payouts")]
   public partial bool AreInstantPayoutsEnabled(FlagContext? context = null);

   [LiveConfig("fee-rate", DefaultValue = "0.029", MinValue = 0.0, MaxValue = 0.25)]
   public partial decimal ProcessingFeeRate(FlagContext? context = null);

   [LiveConfig("settlement-timeout", DefaultValue = "00:00:15")]
   public partial TimeSpan SettlementTimeout(FlagContext? context = null);
}
