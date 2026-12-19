using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Generator.Tests.Fixtures;

[FlagSet(Prefix = "suite", Namespace = "core")]
public sealed partial class FullFeatureFlagSet
{
   [FeatureFlag("express", DefaultValue = false, Description = "Express checkout", Category = "Checkout", BucketAttribute = "tenantId", Tags = ["ga", "payments"])]
   public partial bool IsExpressEnabled(FlagContext? context = null);

   [LiveConfig("max-items", DefaultValue = 50, MinValue = 5, MaxValue = 200)]
   public partial int MaxItems(FlagContext? context = null);

   [LiveConfig("quota-bytes", DefaultValue = 1024L, MinValue = 512, MaxValue = 8192)]
   public partial long QuotaBytes();

   [LiveConfig("sample-rate", DefaultValue = 0.5d, MinValue = 0.1d, MaxValue = 1.0d)]
   public partial double SampleRate(FlagContext context);

   [LiveConfig("tax-rate", DefaultValue = "0.19", MinValue = 0.0, MaxValue = 0.5)]
   public partial decimal TaxRate(FlagContext? context = null);

   [LiveConfig("banner", DefaultValue = "Hello")]
   public partial string Banner(FlagContext? context = null);

   [LiveConfig("http-timeout", DefaultValue = "00:00:05", MinValue = 500, MaxValue = 30000)]
   public partial TimeSpan HttpTimeout(FlagContext? context = null);

   [LiveConfig("sunset-at", DefaultValue = "2027-01-01T00:00:00Z")]
   public partial DateTimeOffset SunsetAt(FlagContext? context = null);

   [LiveConfig("limits-json", DefaultValue = "{\"rps\":100}", IsJson = true)]
   public partial string LimitsJson(FlagContext? context = null);

   [LiveConfig("pricing-tier", DefaultValue = GeneratorPricingTier.Standard)]
   public partial GeneratorPricingTier PricingTier(FlagContext? context = null);
}
