using System.Globalization;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Generator.Tests.Fixtures;
using Beskar.FeatureFlags.Stores;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Generator.Tests;

public sealed class FlagsGeneratorComprehensiveRuntimeTests
{
   [Test]
   [Arguments(-100, 1)]
   [Arguments(0, 1)]
   [Arguments(1, 1)]
   [Arguments(5, 5)]
   [Arguments(10, 10)]
   [Arguments(999, 10)]
   public async Task Int32LiveConfigClampsToConfiguredBounds(int storedValue, int expectedValue)
   {
      var store = new InMemoryFlagStore();
      var flags = RecordFlagSet.Create(new FlagEvaluator(store));

      await RecordFlagSet.Ops.SetRetriesAsync(store, storedValue);
      await Assert.That(flags.Retries()).IsEqualTo(expectedValue);
   }

   [Test]
   [Arguments(0L, 256L)]
   [Arguments(255L, 256L)]
   [Arguments(256L, 256L)]
   [Arguments(2048L, 2048L)]
   [Arguments(4096L, 4096L)]
   [Arguments(100_000L, 4096L)]
   public async Task Int64LiveConfigClampsToConfiguredBounds(long storedValue, long expectedValue)
   {
      var store = new InMemoryFlagStore();
      var flags = RecordFlagSet.Create(new FlagEvaluator(store));

      await RecordFlagSet.Ops.SetBytesAsync(store, storedValue);
      await Assert.That(flags.Bytes()).IsEqualTo(expectedValue);
   }

   [Test]
   [Arguments(-5.0d, 0.0d)]
   [Arguments(0.0d, 0.0d)]
   [Arguments(0.5d, 0.5d)]
   [Arguments(1.0d, 1.0d)]
   [Arguments(5.0d, 1.0d)]
   [Arguments(double.NaN, 0.25d)]
   [Arguments(double.PositiveInfinity, 0.25d)]
   [Arguments(double.NegativeInfinity, 0.25d)]
   public async Task DoubleLiveConfigClampsFiniteValuesAndFallsBackForNonFiniteValues(
      double storedValue,
      double expectedValue)
   {
      var store = new InMemoryFlagStore();
      var flags = RecordFlagSet.Create(new FlagEvaluator(store));

      await RecordFlagSet.Ops.SetRatioAsync(store, storedValue);
      await Assert.That(flags.Ratio()).IsEqualTo(expectedValue);
   }

   [Test]
   [Arguments("-1.0", "0.0")]
   [Arguments("0.0", "0.0")]
   [Arguments("0.125", "0.125")]
   [Arguments("0.25", "0.25")]
   [Arguments("2.5", "0.25")]
   public async Task DecimalLiveConfigClampsToConfiguredBounds(string storedText, string expectedText)
   {
      var store = new InMemoryFlagStore();
      var flags = RecordFlagSet.Create(new FlagEvaluator(store));

      var stored = decimal.Parse(storedText, CultureInfo.InvariantCulture);
      var expected = decimal.Parse(expectedText, CultureInfo.InvariantCulture);

      await RecordFlagSet.Ops.SetFeeAsync(store, stored);
      await Assert.That(flags.Fee()).IsEqualTo(expected);
   }

   [Test]
   [Arguments(0, 100)]
   [Arguments(50, 100)]
   [Arguments(100, 100)]
   [Arguments(2500, 2500)]
   [Arguments(5000, 5000)]
   [Arguments(60000, 5000)]
   public async Task TimeSpanLiveConfigClampsMillisecondBoundsAccurately(int storedMs, int expectedMs)
   {
      var store = new InMemoryFlagStore();
      var flags = RecordFlagSet.Create(new FlagEvaluator(store));

      await RecordFlagSet.Ops.SetDelayAsync(store, TimeSpan.FromMilliseconds(storedMs));
      await Assert.That(flags.Delay()).IsEqualTo(TimeSpan.FromMilliseconds(expectedMs));
   }

   [Test]
   [Arguments("Standard", GeneratorPricingTier.Standard)]
   [Arguments("standard", GeneratorPricingTier.Standard)]
   [Arguments("  GROWTH  ", GeneratorPricingTier.Growth)]
   [Arguments("Enterprise", GeneratorPricingTier.Enterprise)]
   public async Task GeneratedEnumParserHandlesCaseAndWhitespace(string raw, GeneratorPricingTier expected)
   {
      var store = new InMemoryFlagStore();
      var flags = FullFeatureFlagSet.Create(new FlagEvaluator(store));

      await store.SetAsync(FlagDefinition.CreateValue(FullFeatureFlagSet.Keys.PricingTier, FlagValue.FromString(raw)));
      await Assert.That(flags.PricingTier()).IsEqualTo(expected);
   }

   [Test]
   [Arguments(0, GeneratorPricingTier.Standard)]
   [Arguments(1, GeneratorPricingTier.Growth)]
   [Arguments(2, GeneratorPricingTier.Enterprise)]
   public async Task GeneratedEnumParserHandlesNumericValues(int raw, GeneratorPricingTier expected)
   {
      var store = new InMemoryFlagStore();
      var flags = FullFeatureFlagSet.Create(new FlagEvaluator(store));

      await store.SetAsync(FlagDefinition.CreateValue(FullFeatureFlagSet.Keys.PricingTier, FlagValue.FromInt32(raw)));
      await Assert.That(flags.PricingTier()).IsEqualTo(expected);
   }

   [Test]
   public async Task RecordFlagSetDistinguishesFeatureFlagKillSwitchFromLiveConfigBoolKillSwitch()
   {
      var store = new InMemoryFlagStore();
      var flags = RecordFlagSet.Create(new FlagEvaluator(store));

      await RecordFlagSet.Catalog.SeedMissingDefaultsAsync(store);

      await Assert.That(flags.DefaultOnFeature()).IsTrue();
      await Assert.That(flags.LiveBoolConfig()).IsTrue();
      await Assert.That(flags.EscapedText()).IsEqualTo("tab\tquote\"slash\\nl\nend");

      await RecordFlagSet.Ops.KillDefaultOnFeatureAsync(store, active: true);
      var featureEval = flags.EvaluateDefaultOnFeature();
      await Assert.That(featureEval.Reason).IsEqualTo(FlagEvaluationReason.KillSwitch);
      await Assert.That(featureEval.Value).IsFalse();

      await RecordFlagSet.Ops.SetLiveBoolConfigAsync(store, false);
      await Assert.That(flags.LiveBoolConfig()).IsFalse();

      await RecordFlagSet.Ops.KillLiveBoolConfigAsync(store, active: true);
      var liveBoolEval = flags.EvaluateLiveBoolConfig();
      await Assert.That(liveBoolEval.Reason).IsEqualTo(FlagEvaluationReason.KillSwitch);
      await Assert.That(liveBoolEval.Value).IsTrue();
   }

   [Test]
   public async Task CatalogSeedMissingDefaultsDoesNotOverwriteExistingOverridesAndWorksWithDi()
   {
      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags()
         .AddFlagSet<RecordFlagSet>()
         .AddFlagSet<FullFeatureFlagSet>();

      await using var provider = services.BuildServiceProvider(
         new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var recordFlags = provider.GetRequiredService<RecordFlagSet>();

      await RecordFlagSet.Ops.SetRetriesAsync(store, 8);
      await RecordFlagSet.Catalog.SeedMissingDefaultsAsync(store);

      await Assert.That(recordFlags.Retries()).IsEqualTo(8);
      await Assert.That(recordFlags.Ratio()).IsEqualTo(0.25d);
      await Assert.That(provider.GetServices<IFlagCatalog>().Count()).IsEqualTo(2);
   }

   [Test]
   public async Task GeneratedOpsAndConstructorsGuardNullArguments()
   {
      await Assert.That(() => RecordFlagSet.Create(null!)).Throws<ArgumentNullException>();
      await Assert.That(() => PrimaryConstructorFlagSet.Create(null!)).Throws<ArgumentNullException>();
      await Assert.That(async () => await RecordFlagSet.Catalog.SeedMissingDefaultsAsync(null!)).Throws<ArgumentNullException>();
      await Assert.That(async () => await RecordFlagSet.Ops.SetRetriesAsync(null!, 5)).Throws<ArgumentNullException>();
      await Assert.That(async () => await RecordFlagSet.Ops.KillRetriesAsync(null!, true)).Throws<ArgumentNullException>();
      await Assert.That(async () => await RecordFlagSet.Ops.RolloutRetriesAsync(null!, 50d)).Throws<ArgumentNullException>();
   }
}
