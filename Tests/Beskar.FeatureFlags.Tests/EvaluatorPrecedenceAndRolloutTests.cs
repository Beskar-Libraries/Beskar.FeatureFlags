using Beskar.FeatureFlags.Bucketing;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Beskar.FeatureFlags.Tests.Fixtures;
using Beskar.FeatureFlags.Tests.Helpers;

namespace Beskar.FeatureFlags.Tests;

public sealed class EvaluatorPrecedenceAndRolloutTests
{
   [Test]
   [Arguments(true, true, false, false, false, FlagEvaluationReason.GlobalKillSwitch, "global-safe")]
   [Arguments(false, true, false, false, false, FlagEvaluationReason.KillSwitch, "global-safe")]
   [Arguments(false, false, false, false, false, FlagEvaluationReason.Disabled, "off-val")]
   [Arguments(false, false, true, false, false, FlagEvaluationReason.ScheduleInactive, "off-val")]
   [Arguments(false, false, true, true, false, FlagEvaluationReason.PrerequisiteFailed, "off-val")]
   [Arguments(false, false, true, true, true, FlagEvaluationReason.RuleMatch, "rule-val")]
   public async Task EvaluationOrderEnforcesStrictPrecedenceHierarchy(
      bool globalKill,
      bool perFlagKill,
      bool enabled,
      bool insideSchedule,
      bool prereqMet,
      FlagEvaluationReason expectedReason,
      string expectedValue)
   {
      var baseTime = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
      var clock = new ManualTimeProvider(insideSchedule ? baseTime : baseTime.AddHours(-5));
      var store = new InMemoryFlagStore(timeProvider: clock);
      var evaluator = new FlagEvaluator(store, timeProvider: clock);

      await store.SetAsync(FlagDefinition.CreateBoolean("prereq.root", prereqMet));
      await store.SetAsync(new FlagDefinition
      {
         Key = "target.flag",
         ValueKind = FlagValueKind.String,
         Enabled = enabled,
         KillSwitchActive = perFlagKill,
         KillSwitchValue = "global-safe",
         OffValue = "off-val",
         FallthroughValue = "fallthrough-val",
         Schedule = new FlagScheduleWindow(baseTime.AddHours(-1), baseTime.AddHours(1)),
         Prerequisites = [new FlagPrerequisite { FlagKey = "prereq.root", ExpectedValue = FlagValue.True }],
         Rules =
         [
            new FlagRule
            {
               Id = "always-match",
               ServeValue = "rule-val",
               Conditions = [FlagCondition.Equal("userId", "u-1")]
            }
         ]
      });

      if (globalKill)
      {
         await store.SetGlobalKillSwitchAsync(true);
      }

      var eval = evaluator.EvaluateString("target.flag", "caller-default", FlagContext.ForUser("u-1"));

      await Assert.That(eval.Reason).IsEqualTo(expectedReason);
      await Assert.That(eval.Value).IsEqualTo(expectedValue);
   }

   [Test]
   [Arguments(0, "a", "val-a")]
   [Arguments(2999, "a", "val-a")]
   [Arguments(3000, "b", "val-b")]
   [Arguments(7999, "b", "val-b")]
   [Arguments(8000, "c", "val-c")]
   [Arguments(8999, "c", "val-c")]
   [Arguments(9000, "off", "off-fallback")]
   [Arguments(9999, "off", "off-fallback")]
   public async Task MultivariateVariantBoundariesSelectExactBucket(
      int bucket,
      string expectedVariant,
      string expectedValue)
   {
      var bucketer = new ConstantBucketer { BucketValue = bucket };
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store, bucketer: bucketer);

      await store.SetAsync(new FlagDefinition
      {
         Key = "ab.weights",
         ValueKind = FlagValueKind.String,
         Enabled = true,
         OffValue = "off-fallback",
         FallthroughValue = "unused",
         FallthroughVariants =
         [
            new FlagVariantWeight { VariantKey = "neg", Value = "skip", WeightBasisPoints = -100 },
            new FlagVariantWeight { VariantKey = "zero", Value = "skip", WeightBasisPoints = 0 },
            new FlagVariantWeight { VariantKey = "a", Value = "val-a", WeightBasisPoints = 3000 },
            new FlagVariantWeight { VariantKey = "b", Value = "val-b", WeightBasisPoints = 5000 },
            new FlagVariantWeight { VariantKey = "c", Value = "val-c", WeightBasisPoints = 1000 }
         ]
      });

      var eval = evaluator.EvaluateString("ab.weights", "def", FlagContext.ForUser("u-1"));

      await Assert.That(eval.VariantKey).IsEqualTo(expectedVariant);
      await Assert.That(eval.Value).IsEqualTo(expectedValue);
   }

   [Test]
   [Arguments(-50, 0, false)]
   [Arguments(0, 0, false)]
   [Arguments(1, 0, true)]
   [Arguments(1, 1, false)]
   [Arguments(5000, 4999, true)]
   [Arguments(5000, 5000, false)]
   [Arguments(9999, 9998, true)]
   [Arguments(9999, 9999, false)]
   [Arguments(10000, 9999, true)]
   [Arguments(15000, 9999, true)]
   public async Task FallthroughRolloutBasisPointsBoundariesBehaveExactly(
      int rolloutBp,
      int bucket,
      bool expectedInside)
   {
      var bucketer = new ConstantBucketer { BucketValue = bucket };
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store, bucketer: bucketer);

      await store.SetAsync(new FlagDefinition
      {
         Key = "roll.edge",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         FallthroughRolloutBasisPoints = rolloutBp
      });

      var eval = evaluator.EvaluateBool("roll.edge", false, FlagContext.ForUser("u-1"));

      await Assert.That(eval.Value).IsEqualTo(expectedInside);
      await Assert.That(eval.Reason).IsEqualTo(FlagEvaluationReason.PercentageRollout);
   }

   [Test]
   [Arguments(1, true)]
   [Arguments(4, true)]
   [Arguments(7, true)]
   [Arguments(8, true)]
   [Arguments(9, false)]
   [Arguments(10, false)]
   public async Task PrerequisiteDepthEnforcesMaxDepthEightCleanly(int chainLength, bool expectedActive)
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(FlagDefinition.CreateBoolean("chain.0", true));

      for (var i = 1; i <= chainLength; i++)
      {
         await store.SetAsync(new FlagDefinition
         {
            Key = $"chain.{i}",
            ValueKind = FlagValueKind.Boolean,
            Enabled = true,
            OffValue = FlagValue.False,
            FallthroughValue = FlagValue.True,
            Prerequisites = [new FlagPrerequisite { FlagKey = $"chain.{i - 1}", ExpectedValue = FlagValue.True }]
         });
      }

      var eval = evaluator.EvaluateBool($"chain.{chainLength}");

      await Assert.That(eval.Value).IsEqualTo(expectedActive);
      await Assert.That(eval.Reason).IsEqualTo(expectedActive
         ? FlagEvaluationReason.Fallthrough
         : FlagEvaluationReason.PrerequisiteFailed);
   }

   [Test]
   public async Task ThreeNodePrerequisiteCycleAndMultiplePrerequisitesBehaveCorrectly()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(new FlagDefinition
      {
         Key = "tri.a",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         Prerequisites = [new FlagPrerequisite { FlagKey = "tri.b", ExpectedValue = FlagValue.True }]
      });

      await store.SetAsync(new FlagDefinition
      {
         Key = "tri.b",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         Prerequisites = [new FlagPrerequisite { FlagKey = "tri.c", ExpectedValue = FlagValue.True }]
      });

      await store.SetAsync(new FlagDefinition
      {
         Key = "tri.c",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         Prerequisites = [new FlagPrerequisite { FlagKey = "tri.a", ExpectedValue = FlagValue.True }]
      });

      var triEval = evaluator.EvaluateBool("tri.a");
      await Assert.That(triEval.Reason).IsEqualTo(FlagEvaluationReason.PrerequisiteFailed);
      await Assert.That(triEval.Value).IsFalse();

      await store.SetAsync(FlagDefinition.CreateBoolean("multi.p1", true));
      await store.SetAsync(FlagDefinition.CreateValue("multi.p2", FlagValue.FromString("pro")));
      await store.SetAsync(new FlagDefinition
      {
         Key = "multi.child",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         Prerequisites =
         [
            new FlagPrerequisite { FlagKey = "multi.p1", ExpectedValue = FlagValue.True },
            new FlagPrerequisite { FlagKey = "multi.p2", ExpectedValue = FlagValue.FromString("pro") }
         ]
      });

      await Assert.That(evaluator.EvaluateBool("multi.child").Value).IsTrue();

      await store.SetAsync(FlagDefinition.CreateValue("multi.p2", FlagValue.FromString("free")));
      await Assert.That(evaluator.EvaluateBool("multi.child").Reason).IsEqualTo(FlagEvaluationReason.PrerequisiteFailed);
   }

   [Test]
   public async Task AmbientContextIsolatesConcurrentAsyncFlowsDeterministically()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(new FlagDefinition
      {
         Key = "tenant.color",
         ValueKind = FlagValueKind.String,
         Enabled = true,
         FallthroughValue = "gray",
         Rules =
         [
            new FlagRule { Id = "r-red", ServeValue = "red", Conditions = [FlagCondition.Equal("tenantId", "t-red")] },
            new FlagRule { Id = "r-blue", ServeValue = "blue", Conditions = [FlagCondition.Equal("tenantId", "t-blue")] }
         ]
      });

      var gateA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var gateB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var taskA = Task.Run(async () =>
      {
         using (FlagAmbientContext.BeginScope(FlagContext.ForTenant("t-red")))
         {
            gateA.SetResult();
            await gateB.Task;
            return evaluator.EvaluateString("tenant.color").Value;
         }
      });

      var taskB = Task.Run(async () =>
      {
         using (FlagAmbientContext.BeginScope(FlagContext.ForTenant("t-blue")))
         {
            await gateA.Task;
            gateB.SetResult();
            return evaluator.EvaluateString("tenant.color").Value;
         }
      });

      var results = await Task.WhenAll(taskA, taskB);

      await Assert.That(results[0]).IsEqualTo("red");
      await Assert.That(results[1]).IsEqualTo("blue");
      await Assert.That(FlagAmbientContext.Current).IsNull();
   }

   [Test]
   public async Task BucketersAreMonotonicAcrossRolloutThresholdsAndSupportUnicodeAndLongKeys()
   {
      IFlagBucketer[] bucketers = [MurmurFnvFlagBucketer.Shared, Fnv1aFlagBucketer.Shared];

      string[] subjects =
      [
         "user-1",
         "пользователь-42",
         "ユーザー-🚀-99",
         new string('λ', 180)
      ];

      for (var b = 0; b < bucketers.Length; b++)
      {
         var bucketer = bucketers[b];

         for (var s = 0; s < subjects.Length; s++)
         {
            var bucket = bucketer.ComputeBucket("checkout.🚀.flag", subjects[s]);

            await Assert.That(bucket).IsGreaterThanOrEqualTo(0);
            await Assert.That(bucket).IsLessThan(10_000);
            await Assert.That(bucketer.ComputeBucket("checkout.🚀.flag", subjects[s])).IsEqualTo(bucket);

            var in10 = bucket < 1000;
            var in25 = bucket < 2500;
            var in50 = bucket < 5000;
            var in100 = bucket < 10_000;

            await Assert.That(!in10 || in25).IsTrue();
            await Assert.That(!in25 || in50).IsTrue();
            await Assert.That(in100).IsTrue();
         }
      }
   }

   [Test]
   public async Task EmptyFlagValuesOnFallthroughOffAndKillSwitchSubstituteCallerDefault()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(new FlagDefinition
      {
         Key = "empty.vals",
         ValueKind = FlagValueKind.Int32,
         Enabled = true,
         KillSwitchValue = FlagValue.None,
         OffValue = FlagValue.None,
         FallthroughValue = FlagValue.None
      });

      var fastEval = evaluator.EvaluateInt32("empty.vals", defaultValue: 77);
      await Assert.That(fastEval.Value).IsEqualTo(77);
      await Assert.That(fastEval.Reason).IsEqualTo(FlagEvaluationReason.Fallthrough);

      await store.SetAsync(new FlagDefinition
      {
         Key = "empty.vals",
         ValueKind = FlagValueKind.Int32,
         Enabled = false,
         KillSwitchValue = FlagValue.None,
         OffValue = FlagValue.None,
         FallthroughValue = FlagValue.None
      });

      var offEval = evaluator.EvaluateInt32("empty.vals", defaultValue: 88);
      await Assert.That(offEval.Value).IsEqualTo(88);
      await Assert.That(offEval.Reason).IsEqualTo(FlagEvaluationReason.Disabled);

      await store.SetKillSwitchAsync("empty.vals", true);
      var killEval = evaluator.EvaluateInt32("empty.vals", defaultValue: 99);
      await Assert.That(killEval.Value).IsEqualTo(99);
      await Assert.That(killEval.Reason).IsEqualTo(FlagEvaluationReason.KillSwitch);

      await store.SetGlobalKillSwitchAsync(true);
      var globalEval = evaluator.EvaluateInt32("empty.vals", defaultValue: 111);
      await Assert.That(globalEval.Value).IsEqualTo(111);
      await Assert.That(globalEval.Reason).IsEqualTo(FlagEvaluationReason.GlobalKillSwitch);
   }

   [Test]
   public async Task EvaluatorNullGuardsAndEnricherChainingWorkCorrectly()
   {
      await Assert.That(() => new FlagEvaluator(null!)).Throws<ArgumentNullException>();

      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store, enrichers: [new TestEnvironmentEnricher()]);

      await Assert.That(() => evaluator.EvaluateRaw(null!, FlagValue.False)).Throws<ArgumentNullException>();
      await Assert.That(() => evaluator.EvaluateJson<RateLimitConfig>("k", null!, new RateLimitConfig(1, "a"))).Throws<ArgumentNullException>();
   }

   [Test]
   public async Task RuleBucketAttributeOverridesFlagDefaultBucketAttribute()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store, bucketer: MurmurFnvFlagBucketer.Shared);

      var tenantBucket = MurmurFnvFlagBucketer.Shared.ComputeBucket("bucket.override", "tenant-special");

      await store.SetAsync(new FlagDefinition
      {
         Key = "bucket.override",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         BucketAttribute = "userId",
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.False,
         Rules =
         [
            new FlagRule
            {
               Id = "tenant-rollout",
               ServeValue = FlagValue.True,
               BucketAttribute = "tenantId",
               RolloutBasisPoints = tenantBucket + 1,
               Conditions = [FlagCondition.Equal("region", "eu")]
            }
         ]
      });

      var userA = new FlagContext { UserId = "user-a", TenantId = "tenant-special", Region = "eu" };
      var userB = new FlagContext { UserId = "user-b", TenantId = "tenant-special", Region = "eu" };

      await Assert.That(evaluator.EvaluateBool("bucket.override", false, userA).Value).IsTrue();
      await Assert.That(evaluator.EvaluateBool("bucket.override", false, userB).Value).IsTrue();
   }
}
