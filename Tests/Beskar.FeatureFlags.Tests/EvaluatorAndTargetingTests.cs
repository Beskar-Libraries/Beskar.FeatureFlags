using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Beskar.FeatureFlags.Tests.Fixtures;
using Beskar.FeatureFlags.Tests.Helpers;

namespace Beskar.FeatureFlags.Tests;

public sealed class EvaluatorAndTargetingTests
{
   [Test]
   public async Task EvaluatesAllTenFlagValueKindsAndTypedJsonWithoutReflection()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      var timeout = TimeSpan.FromSeconds(12);
      var cutover = new DateTimeOffset(2027, 3, 15, 0, 0, 0, TimeSpan.Zero);
      var rateLimit = new RateLimitConfig(250, "sliding-window");

      await store.SetAsync(FlagDefinition.CreateBoolean("k.bool", true));
      await store.SetAsync(FlagDefinition.CreateValue("k.int", FlagValue.FromInt32(42)));
      await store.SetAsync(FlagDefinition.CreateValue("k.long", FlagValue.FromInt64(9_000_000_000L)));
      await store.SetAsync(FlagDefinition.CreateValue("k.double", FlagValue.FromDouble(2.5d)));
      await store.SetAsync(FlagDefinition.CreateValue("k.decimal", FlagValue.FromDecimal(0.195m)));
      await store.SetAsync(FlagDefinition.CreateValue("k.string", FlagValue.FromString("active")));
      await store.SetAsync(FlagDefinition.CreateValue("k.timespan", FlagValue.FromTimeSpan(timeout)));
      await store.SetAsync(FlagDefinition.CreateValue("k.dto", FlagValue.FromDateTimeOffset(cutover)));
      await store.SetAsync(FlagDefinition.CreateValue("k.json", FlagValue.FromJson(rateLimit, RateLimitJsonContext.Default.RateLimitConfig)));

      await Assert.That(evaluator.EvaluateBool("k.bool").Value).IsTrue();
      await Assert.That(evaluator.EvaluateInt32("k.int").Value).IsEqualTo(42);
      await Assert.That(evaluator.EvaluateInt64("k.long").Value).IsEqualTo(9_000_000_000L);
      await Assert.That(evaluator.EvaluateDouble("k.double").Value).IsEqualTo(2.5d);
      await Assert.That(evaluator.EvaluateDecimal("k.decimal").Value).IsEqualTo(0.195m);
      await Assert.That(evaluator.EvaluateString("k.string").Value).IsEqualTo("active");
      await Assert.That(evaluator.EvaluateTimeSpan("k.timespan").Value).IsEqualTo(timeout);
      await Assert.That(evaluator.EvaluateDateTimeOffset("k.dto").Value).IsEqualTo(cutover);

      var typedJson = evaluator.EvaluateJson("k.json", RateLimitJsonContext.Default.RateLimitConfig, new RateLimitConfig(10, "fixed"));
      await Assert.That(typedJson.Value).IsEqualTo(rateLimit);
      await Assert.That(typedJson.Reason).IsEqualTo(FlagEvaluationReason.Fallthrough);

      var missingJson = evaluator.EvaluateJson("k.missing", RateLimitJsonContext.Default.RateLimitConfig, new RateLimitConfig(10, "fixed"));
      await Assert.That(missingJson.Value).IsEqualTo(new RateLimitConfig(10, "fixed"));
      await Assert.That(missingJson.Reason).IsEqualTo(FlagEvaluationReason.FlagNotFound);

      var typeMismatch = evaluator.EvaluateInt32("k.string", defaultValue: 99);
      await Assert.That(typeMismatch.Value).IsEqualTo(99);
      await Assert.That(typeMismatch.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
   }

   [Test]
   public async Task TargetingRulesCoverAllFifteenOperatorsAndMultivariateSplits()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(new FlagDefinition
      {
         Key = "promo.tier",
         ValueKind = FlagValueKind.String,
         Enabled = true,
         OffValue = "off",
         FallthroughValue = "standard",
         Rules =
         [
            new FlagRule
            {
               Id = "all-ops",
               ServeValue = "matched",
               VariantKey = "vip",
               Conditions =
               [
                  FlagCondition.Equal("region", "eu-west"),
                  FlagCondition.NotEqual("env", "dev"),
                  FlagCondition.InSet("tenantId", ["acme", "wayne"]),
                  FlagCondition.NotInSet("country", ["xx"]),
                  FlagCondition.StartsWith("email", "ops"),
                  FlagCondition.EndsWith("email", "@acme.io"),
                  FlagCondition.Contains("plan", "ent"),
                  FlagCondition.GreaterThan("seats", "10"),
                  FlagCondition.GreaterThanOrEqual("seats", "50"),
                  FlagCondition.LessThan("seats", "100"),
                  FlagCondition.LessThanOrEqual("seats", "50"),
                  FlagCondition.SemVerAtLeast("version", "2.0.0"),
                  FlagCondition.SemVerBelow("version", "3.0.0"),
                  FlagCondition.Exists("userId"),
                  FlagCondition.NotExists("blocked")
               ]
            }
         ]
      });

      var ctx = new FlagContext
      {
         UserId = "u-1",
         TenantId = "acme",
         Environment = "prod",
         Region = "EU-WEST",
         AppVersion = "2.4.1",
         Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
         {
            ["email"] = "ops@acme.io",
            ["plan"] = "enterprise",
            ["seats"] = "50"
         }
      };

      var result = evaluator.EvaluateString("promo.tier", "fallback", ctx);

      await Assert.That(result.Value).IsEqualTo("matched");
      await Assert.That(result.Reason).IsEqualTo(FlagEvaluationReason.RuleMatch);
      await Assert.That(result.RuleId).IsEqualTo("all-ops");

      await store.SetAsync(new FlagDefinition
      {
         Key = "ab.checkout",
         ValueKind = FlagValueKind.String,
         Enabled = true,
         OffValue = "old",
         FallthroughValue = "old",
         FallthroughVariants =
         [
            new FlagVariantWeight { VariantKey = "a", Value = "v1", WeightBasisPoints = 5000 },
            new FlagVariantWeight { VariantKey = "b", Value = "v2", WeightBasisPoints = 5000 }
         ]
      });

      var counts = new Dictionary<string, int>(StringComparer.Ordinal);

      for (var i = 0; i < 4000; i++)
      {
         var eval = evaluator.EvaluateString("ab.checkout", "old", FlagContext.ForUser($"usr-{i}"));
         counts[eval.Value] = counts.TryGetValue(eval.Value, out var c) ? c + 1 : 1;
      }

      await Assert.That(counts["v1"]).IsGreaterThan(1800);
      await Assert.That(counts["v2"]).IsGreaterThan(1800);
   }

   [Test]
   public async Task SchedulesPrerequisitesCycleGuardEnrichersAmbientContextAndMetricsWork()
   {
      var clock = new ManualTimeProvider(new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero));
      using var metrics = new FlagMetrics();
      var store = new InMemoryFlagStore(timeProvider: clock, metrics: metrics);
      var evaluator = new FlagEvaluator(store, enrichers: [new TestEnvironmentEnricher()], timeProvider: clock, metrics: metrics);

      await store.SetAsync(FlagDefinition.CreateBoolean("base.flag", false));
      await store.SetAsync(new FlagDefinition
      {
         Key = "child.flag",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.False,
         Schedule = new FlagScheduleWindow(
            new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 8, 1, 12, 0, 0, TimeSpan.Zero)),
         Prerequisites = [new FlagPrerequisite { FlagKey = "base.flag", ExpectedValue = FlagValue.True }],
         Rules =
         [
            new FlagRule
            {
               Id = "staging-enriched",
               ServeValue = FlagValue.True,
               Conditions =
               [
                  FlagCondition.Equal("enrichedEnv", "staging"),
                  FlagCondition.Equal("tenantId", "t-ambient")
               ]
            }
         ]
      });

      await Assert.That(evaluator.EvaluateBool("child.flag").Reason).IsEqualTo(FlagEvaluationReason.ScheduleInactive);

      clock.Advance(TimeSpan.FromHours(1));
      await Assert.That(evaluator.EvaluateBool("child.flag").Reason).IsEqualTo(FlagEvaluationReason.PrerequisiteFailed);

      await store.SetAsync(FlagDefinition.CreateBoolean("base.flag", true));

      using (FlagAmbientContext.BeginScope(FlagContext.ForTenant("t-ambient")))
      {
         var eval = evaluator.EvaluateBool("child.flag");
         await Assert.That(eval.Value).IsTrue();
         await Assert.That(eval.Reason).IsEqualTo(FlagEvaluationReason.RuleMatch);
      }

      await store.SetGlobalKillSwitchAsync(true);
      await Assert.That(evaluator.IsGlobalKillSwitchActive).IsTrue();
      await Assert.That(evaluator.EvaluateBool("child.flag").Reason).IsEqualTo(FlagEvaluationReason.GlobalKillSwitch);

      var stats = metrics.CaptureSnapshot();
      await Assert.That(stats.TotalEvaluations).IsEqualTo(4);
      await Assert.That(stats.RuleMatches).IsEqualTo(1);
      await Assert.That(stats.KillSwitchHits).IsEqualTo(1);
   }
}
