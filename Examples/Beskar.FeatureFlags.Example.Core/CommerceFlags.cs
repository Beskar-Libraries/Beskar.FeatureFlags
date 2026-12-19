using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Example.Core;

[FlagSet(Prefix = "commerce", Namespace = "prod")]
public sealed partial class CommerceFlags
{
   [FeatureFlag("express-checkout", DefaultValue = false, Description = "One-click express checkout", BucketAttribute = "tenantId", Tags = ["checkout", "ga"])]
   public partial bool IsExpressCheckoutEnabled(FlagContext? context = null);

   [LiveConfig("max-cart-items", DefaultValue = 50, MinValue = 5, MaxValue = 250)]
   public partial int MaxCartItems(FlagContext? context = null);

   [LiveConfig("platform-fee", DefaultValue = "0.025", MinValue = 0.0, MaxValue = 0.15)]
   public partial decimal PlatformFee(FlagContext? context = null);

   [LiveConfig("upstream-timeout", DefaultValue = "00:00:05", MinValue = 500, MaxValue = 30000)]
   public partial TimeSpan UpstreamTimeout(FlagContext? context = null);

   [LiveConfig("sunset-date", DefaultValue = "2027-06-01T00:00:00Z")]
   public partial DateTimeOffset LegacyApiSunset(FlagContext? context = null);

   [LiveConfig("rate-limit-policy", DefaultValue = "{\"RequestsPerSecond\":100,\"Algorithm\":\"token-bucket\"}", IsJson = true)]
   public partial string RateLimitPolicyJson(FlagContext? context = null);

   [LiveConfig("ranking-model", DefaultValue = "bm25")]
   public partial string SearchRankingModel(FlagContext? context = null);

   [LiveConfig("pricing-tier", DefaultValue = CheckoutPricingTier.Standard)]
   public partial CheckoutPricingTier PricingTier(FlagContext? context = null);
}
