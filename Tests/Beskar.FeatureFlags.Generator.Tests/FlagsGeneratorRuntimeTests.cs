using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Generator.Tests.Fixtures;
using Beskar.FeatureFlags.Stores;

namespace Beskar.FeatureFlags.Generator.Tests;

public sealed class FlagsGeneratorRuntimeTests
{
   [Test]
   public async Task GeneratedFlagSetSupportsAllTenValueKindsAndClamping()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);
      var flags = FullFeatureFlagSet.Create(evaluator);

      await Assert.That(FullFeatureFlagSet.Catalog.Namespace).IsEqualTo("core");
      await Assert.That(FullFeatureFlagSet.Catalog.Descriptors.Count).IsEqualTo(10);

      await FullFeatureFlagSet.Catalog.SeedMissingDefaultsAsync(store);

      await Assert.That(flags.IsExpressEnabled()).IsFalse();
      await Assert.That(flags.MaxItems()).IsEqualTo(50);
      await Assert.That(flags.QuotaBytes()).IsEqualTo(1024L);
      await Assert.That(flags.SampleRate(FlagContext.Empty)).IsEqualTo(0.5d);
      await Assert.That(flags.TaxRate()).IsEqualTo(0.19m);
      await Assert.That(flags.Banner()).IsEqualTo("Hello");
      await Assert.That(flags.HttpTimeout()).IsEqualTo(TimeSpan.FromSeconds(5));
      await Assert.That(flags.SunsetAt()).IsEqualTo(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
      await Assert.That(flags.LimitsJson()).IsEqualTo("{\"rps\":100}");
      await Assert.That(flags.PricingTier()).IsEqualTo(GeneratorPricingTier.Standard);

      await FullFeatureFlagSet.Ops.SetIsExpressEnabledAsync(store, true);
      await FullFeatureFlagSet.Ops.SetMaxItemsAsync(store, 999);
      await FullFeatureFlagSet.Ops.SetQuotaBytesAsync(store, 100L);
      await FullFeatureFlagSet.Ops.SetSampleRateAsync(store, 5.0d);
      await FullFeatureFlagSet.Ops.SetTaxRateAsync(store, 0.99m);
      await FullFeatureFlagSet.Ops.SetHttpTimeoutAsync(store, TimeSpan.FromMinutes(2));
      await FullFeatureFlagSet.Ops.SetSunsetAtAsync(store, new DateTimeOffset(2028, 5, 1, 0, 0, 0, TimeSpan.Zero));
      await FullFeatureFlagSet.Ops.SetLimitsJsonAsync(store, "{\"rps\":500}");
      await FullFeatureFlagSet.Ops.SetPricingTierAsync(store, GeneratorPricingTier.Enterprise);

      await Assert.That(flags.IsExpressEnabled()).IsTrue();
      await Assert.That(flags.MaxItems()).IsEqualTo(200);
      await Assert.That(flags.QuotaBytes()).IsEqualTo(512L);
      await Assert.That(flags.SampleRate(FlagContext.Empty)).IsEqualTo(1.0d);
      await Assert.That(flags.TaxRate()).IsEqualTo(0.5m);
      await Assert.That(flags.HttpTimeout()).IsEqualTo(TimeSpan.FromSeconds(30));
      await Assert.That(flags.SunsetAt()).IsEqualTo(new DateTimeOffset(2028, 5, 1, 0, 0, 0, TimeSpan.Zero));
      await Assert.That(flags.LimitsJson()).IsEqualTo("{\"rps\":500}");
      await Assert.That(flags.PricingTier()).IsEqualTo(GeneratorPricingTier.Enterprise);

      await FullFeatureFlagSet.Ops.SetHttpTimeoutAsync(store, TimeSpan.FromMilliseconds(10));
      await Assert.That(flags.HttpTimeout()).IsEqualTo(TimeSpan.FromMilliseconds(500));

      await FullFeatureFlagSet.Ops.KillIsExpressEnabledAsync(store, true, FlagMutationContext.By("oncall"));
      var killed = flags.EvaluateIsExpressEnabled();

      await Assert.That(killed.Value).IsFalse();
      await Assert.That(killed.Reason).IsEqualTo(FlagEvaluationReason.KillSwitch);
      await Assert.That(killed.IsKillSwitch).IsTrue();
   }

   [Test]
   public async Task GeneratedEnumParsesCaseInsensitiveStringNumericAndRejectsUnknown()
   {
      var store = new InMemoryFlagStore();
      var flags = FullFeatureFlagSet.Create(new FlagEvaluator(store));

      await store.SetAsync(FlagDefinition.CreateValue(FullFeatureFlagSet.Keys.PricingTier, FlagValue.FromString("GROWTH")));
      await Assert.That(flags.PricingTier()).IsEqualTo(GeneratorPricingTier.Growth);

      await store.SetAsync(FlagDefinition.CreateValue(FullFeatureFlagSet.Keys.PricingTier, FlagValue.FromInt32(2)));
      await Assert.That(flags.PricingTier()).IsEqualTo(GeneratorPricingTier.Enterprise);

      await store.SetAsync(FlagDefinition.CreateValue(FullFeatureFlagSet.Keys.PricingTier, FlagValue.FromString("invalid")));
      var mismatch = flags.EvaluatePricingTier();

      await Assert.That(mismatch.Value).IsEqualTo(GeneratorPricingTier.Standard);
      await Assert.That(mismatch.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
   }
}
