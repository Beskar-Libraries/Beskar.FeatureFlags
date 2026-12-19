using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Beskar.FeatureFlags.Tests.Fixtures;
using Beskar.FeatureFlags.Tests.Helpers;

namespace Beskar.FeatureFlags.Tests;

public sealed class EvaluatorEdgeCaseTests
{
   [Test]
   public async Task EvaluateJsonPreservesKillSwitchDisabledScheduleAndPrerequisiteReasons()
   {
      var clock = new ManualTimeProvider(new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero));
      var store = new InMemoryFlagStore(timeProvider: clock);
      var evaluator = new FlagEvaluator(store, timeProvider: clock);
      var fallback = new RateLimitConfig(10, "safe");

      await store.SetAsync(new FlagDefinition
      {
         Key = "json.disabled",
         ValueKind = FlagValueKind.Json,
         Enabled = false,
         OffValue = FlagValue.None,
         FallthroughValue = FlagValue.FromJson("{\"RequestsPerSecond\":99,\"Strategy\":\"burst\"}")
      });

      await store.SetAsync(new FlagDefinition
      {
         Key = "json.killed",
         ValueKind = FlagValueKind.Json,
         Enabled = true,
         KillSwitchActive = true,
         KillSwitchValue = FlagValue.None,
         FallthroughValue = FlagValue.FromJson("{\"RequestsPerSecond\":99,\"Strategy\":\"burst\"}")
      });

      await store.SetAsync(new FlagDefinition
      {
         Key = "json.scheduled",
         ValueKind = FlagValueKind.Json,
         Enabled = true,
         OffValue = FlagValue.None,
         FallthroughValue = FlagValue.FromJson("{\"RequestsPerSecond\":99,\"Strategy\":\"burst\"}"),
         Schedule = new FlagScheduleWindow(new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero), null)
      });

      await store.SetAsync(new FlagDefinition
      {
         Key = "json.prereq",
         ValueKind = FlagValueKind.Json,
         Enabled = true,
         OffValue = FlagValue.None,
         FallthroughValue = FlagValue.FromJson("{\"RequestsPerSecond\":99,\"Strategy\":\"burst\"}"),
         Prerequisites = [new FlagPrerequisite { FlagKey = "missing.prereq", ExpectedValue = FlagValue.True }]
      });

      await store.SetAsync(new FlagDefinition
      {
         Key = "json.malformed",
         ValueKind = FlagValueKind.Json,
         Enabled = true,
         FallthroughValue = FlagValue.FromJson("{broken-json")
      });

      var disabledEval = evaluator.EvaluateJson("json.disabled", RateLimitJsonContext.Default.RateLimitConfig, fallback);
      var killedEval = evaluator.EvaluateJson("json.killed", RateLimitJsonContext.Default.RateLimitConfig, fallback);
      var scheduledEval = evaluator.EvaluateJson("json.scheduled", RateLimitJsonContext.Default.RateLimitConfig, fallback);
      var prereqEval = evaluator.EvaluateJson("json.prereq", RateLimitJsonContext.Default.RateLimitConfig, fallback);
      var malformedEval = evaluator.EvaluateJson("json.malformed", RateLimitJsonContext.Default.RateLimitConfig, fallback);

      await Assert.That(disabledEval.Reason).IsEqualTo(FlagEvaluationReason.Disabled);
      await Assert.That(disabledEval.Value).IsEqualTo(fallback);
      await Assert.That(killedEval.Reason).IsEqualTo(FlagEvaluationReason.KillSwitch);
      await Assert.That(killedEval.IsKillSwitch).IsTrue();
      await Assert.That(scheduledEval.Reason).IsEqualTo(FlagEvaluationReason.ScheduleInactive);
      await Assert.That(prereqEval.Reason).IsEqualTo(FlagEvaluationReason.PrerequisiteFailed);
      await Assert.That(malformedEval.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);

      await store.SetGlobalKillSwitchAsync(true);
      var globalKillEval = evaluator.EvaluateJson("json.not-seeded", RateLimitJsonContext.Default.RateLimitConfig, fallback);
      await Assert.That(globalKillEval.Reason).IsEqualTo(FlagEvaluationReason.GlobalKillSwitch);
      await Assert.That(globalKillEval.Value).IsEqualTo(fallback);
   }

   [Test]
   public async Task RuleLevelRolloutsVariantsCaseSensitivityAndMissingAttributesWorkAccurately()
   {
      var bucketer = new ConstantBucketer { BucketValue = 4000 };
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store, bucketer: bucketer);

      await store.SetAsync(new FlagDefinition
      {
         Key = "rule.rollout",
         ValueKind = FlagValueKind.String,
         Enabled = true,
         OffValue = "off",
         FallthroughValue = "fallthrough",
         Rules =
         [
            new FlagRule
            {
               Id = "rule-1-20pct",
               ServeValue = "from-rule-1",
               VariantKey = "r1",
               RolloutBasisPoints = 2000,
               Conditions = [FlagCondition.Equal("region", "EU", caseSensitive: true)]
            },
            new FlagRule
            {
               Id = "rule-2-variants",
               Conditions = [FlagCondition.Equal("region", "EU", caseSensitive: true)],
               RolloutVariants =
               [
                  new FlagVariantWeight { VariantKey = "zero", Value = "never", WeightBasisPoints = 0 },
                  new FlagVariantWeight { VariantKey = "v-a", Value = "alpha", WeightBasisPoints = 3000 },
                  new FlagVariantWeight { VariantKey = "v-b", Value = "beta", WeightBasisPoints = 3000 }
               ]
            },
            new FlagRule
            {
               Id = "rule-3-missing-attr-checks",
               ServeValue = "missing-ok",
               Conditions =
               [
                  FlagCondition.NotEqual("absentAttr", "blocked"),
                  FlagCondition.NotInSet("absentAttr", ["a", "b"]),
                  FlagCondition.NotExists("absentAttr")
               ]
            }
         ]
      });

      var euUpper = new FlagContext { UserId = "u-1", Region = "EU" };
      var euLower = new FlagContext { UserId = "u-1", Region = "eu" };

      var hitRule2 = evaluator.EvaluateString("rule.rollout", "def", euUpper);
      await Assert.That(hitRule2.Value).IsEqualTo("beta");
      await Assert.That(hitRule2.RuleId).IsEqualTo("rule-2-variants");
      await Assert.That(hitRule2.VariantKey).IsEqualTo("v-b");
      await Assert.That(hitRule2.Reason).IsEqualTo(FlagEvaluationReason.PercentageRollout);

      bucketer.BucketValue = 1000;
      var hitRule1 = evaluator.EvaluateString("rule.rollout", "def", euUpper);
      await Assert.That(hitRule1.Value).IsEqualTo("from-rule-1");
      await Assert.That(hitRule1.RuleId).IsEqualTo("rule-1-20pct");

      bucketer.BucketValue = 9000;
      var fellPastVariants = evaluator.EvaluateString("rule.rollout", "def", euUpper);
      await Assert.That(fellPastVariants.Value).IsEqualTo("missing-ok");
      await Assert.That(fellPastVariants.RuleId).IsEqualTo("rule-3-missing-attr-checks");

      var lowerCaseSkippedCaseSensitive = evaluator.EvaluateString("rule.rollout", "def", euLower);
      await Assert.That(lowerCaseSkippedCaseSensitive.Value).IsEqualTo("missing-ok");

      var emptySubject = new FlagContext { Region = "EU" };
      bucketer.BucketValue = 500;
      var emptySubjEval = evaluator.EvaluateString("rule.rollout", "def", emptySubject);
      await Assert.That(emptySubjEval.Value).IsEqualTo("missing-ok");
   }

   [Test]
   public async Task PrerequisiteCycleGuardAndKilledPrerequisiteFailClosed()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(new FlagDefinition
      {
         Key = "cycle.a",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         Prerequisites = [new FlagPrerequisite { FlagKey = "cycle.b", ExpectedValue = FlagValue.True }]
      });

      await store.SetAsync(new FlagDefinition
      {
         Key = "cycle.b",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         Prerequisites = [new FlagPrerequisite { FlagKey = "cycle.a", ExpectedValue = FlagValue.True }]
      });

      var cycleEval = evaluator.EvaluateBool("cycle.a");
      await Assert.That(cycleEval.Value).IsFalse();
      await Assert.That(cycleEval.Reason).IsEqualTo(FlagEvaluationReason.PrerequisiteFailed);

      await store.SetAsync(FlagDefinition.CreateBoolean("parent.flag", true).WithKillSwitch(true, FlagValue.True));
      await store.SetAsync(new FlagDefinition
      {
         Key = "dep.flag",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         Prerequisites = [new FlagPrerequisite { FlagKey = "parent.flag", ExpectedValue = FlagValue.True }]
      });

      var killedPrereq = evaluator.EvaluateBool("dep.flag");
      await Assert.That(killedPrereq.Value).IsFalse();
      await Assert.That(killedPrereq.Reason).IsEqualTo(FlagEvaluationReason.PrerequisiteFailed);
   }

   [Test]
   public async Task NestedAmbientContextsAndExplicitOverrideRestoreProperly()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(new FlagDefinition
      {
         Key = "tenant.greeting",
         ValueKind = FlagValueKind.String,
         Enabled = true,
         FallthroughValue = "default",
         Rules =
         [
            new FlagRule { Id = "outer", ServeValue = "hi-outer", Conditions = [FlagCondition.Equal("tenantId", "outer")] },
            new FlagRule { Id = "inner", ServeValue = "hi-inner", Conditions = [FlagCondition.Equal("tenantId", "inner")] },
            new FlagRule { Id = "explicit", ServeValue = "hi-explicit", Conditions = [FlagCondition.Equal("tenantId", "explicit")] }
         ]
      });

      await Assert.That(FlagAmbientContext.Current).IsNull();

      using (FlagAmbientContext.BeginScope(FlagContext.ForTenant("outer")))
      {
         await Assert.That(evaluator.EvaluateString("tenant.greeting").Value).IsEqualTo("hi-outer");

         using (FlagAmbientContext.BeginScope(FlagContext.ForTenant("inner")))
         {
            await Assert.That(evaluator.EvaluateString("tenant.greeting").Value).IsEqualTo("hi-inner");
            await Assert.That(evaluator.EvaluateString("tenant.greeting", "d", FlagContext.ForTenant("explicit")).Value).IsEqualTo("hi-explicit");
         }

         await Assert.That(evaluator.EvaluateString("tenant.greeting").Value).IsEqualTo("hi-outer");
      }

      await Assert.That(FlagAmbientContext.Current).IsNull();
      await Assert.That(evaluator.EvaluateString("tenant.greeting").Value).IsEqualTo("default");
   }

   [Test]
   public async Task AllTypedEvaluatorsHandleTypeMismatchOnSlowAndFastPaths()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(FlagDefinition.CreateBoolean("only.bool", true));
      await store.SetAsync(FlagDefinition.CreateValue("only.string", FlagValue.FromString("not-valid-any")));

      await Assert.That(evaluator.EvaluateBool("only.string", true).Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
      await Assert.That(evaluator.EvaluateInt32("only.string", 7).Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
      await Assert.That(evaluator.EvaluateInt64("only.string", 8L).Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
      await Assert.That(evaluator.EvaluateDouble("only.string", 9d).Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
      await Assert.That(evaluator.EvaluateDecimal("only.string", 10m).Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
      await Assert.That(evaluator.EvaluateString("only.bool", "s").Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
      await Assert.That(evaluator.EvaluateTimeSpan("only.string", TimeSpan.FromSeconds(1)).Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
      await Assert.That(evaluator.EvaluateDateTimeOffset("only.string", DateTimeOffset.UnixEpoch).Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
      await Assert.That(evaluator.EvaluateJson("only.bool", "{}").Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
   }

   [Test]
   public async Task NumericComparisonOperatorsRejectNaNContextValues()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(new FlagDefinition
      {
         Key = "risk.fast-track",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.False,
         Rules =
         [
            new FlagRule
            {
               Id = "low-risk-lt",
               ServeValue = FlagValue.True,
               Conditions = [FlagCondition.LessThan("riskScore", "10")]
            },
            new FlagRule
            {
               Id = "low-risk-lte",
               ServeValue = FlagValue.True,
               Conditions = [FlagCondition.LessThanOrEqual("age", "18")]
            }
         ]
      });

      var nanRiskContext = FlagContext.ForUser("u-nan").WithAttribute("riskScore", "NaN");
      var nanAgeContext = FlagContext.ForUser("u-nan-age").WithAttribute("age", "NaN");

      var ltResult = evaluator.EvaluateBool("risk.fast-track", false, nanRiskContext);
      var lteResult = evaluator.EvaluateBool("risk.fast-track", false, nanAgeContext);

      await Assert.That(ltResult.Value).IsFalse();
      await Assert.That(ltResult.Reason).IsEqualTo(FlagEvaluationReason.Fallthrough);
      await Assert.That(lteResult.Value).IsFalse();
      await Assert.That(lteResult.Reason).IsEqualTo(FlagEvaluationReason.Fallthrough);
   }

   [Test]
   public async Task SemVerConditionsComparePreReleaseNumericIdentifiersCorrectly()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(new FlagDefinition
      {
         Key = "mobile.beta-feature",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.False,
         Rules =
         [
            new FlagRule
            {
               Id = "beta-2-or-higher",
               ServeValue = FlagValue.True,
               Conditions = [FlagCondition.SemVerAtLeast("version", "2.0.0-beta.2")]
            }
         ]
      });

      var beta10 = new FlagContext { UserId = "u-1", AppVersion = "2.0.0-beta.10" };
      var eval = evaluator.EvaluateBool("mobile.beta-feature", false, beta10);

      await Assert.That(eval.Value).IsTrue();
      await Assert.That(eval.Reason).IsEqualTo(FlagEvaluationReason.RuleMatch);
   }
}
