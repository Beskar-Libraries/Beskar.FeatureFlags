using System.Text;
using Beskar.FeatureFlags.Bucketing;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Serialization;
using Beskar.FeatureFlags.Stores;
using Beskar.FeatureFlags.Tests.Fixtures;

namespace Beskar.FeatureFlags.Tests;

public sealed class ExhaustiveBranchCoverageTests
{
   [Test]
   public async Task SemVerComparerHandlesAllOrderingAndInvalidBranches()
   {
      await Assert.That(SemVerComparer.TryCompare("1.0.0-alpha", "1.0.0-beta", out var c1) && c1 < 0).IsTrue();
      await Assert.That(SemVerComparer.TryCompare("1.0.0", "1.0.0-rc.1", out var c2) && c2 > 0).IsTrue();
      await Assert.That(SemVerComparer.TryCompare("V2.0.0", "1.9.9", out var c3) && c3 > 0).IsTrue();
      await Assert.That(SemVerComparer.TryCompare("3", "2.9.9", out var c4) && c4 > 0).IsTrue();
      await Assert.That(SemVerComparer.TryCompare("1.2.3", "1.2.4", out var c5) && c5 < 0).IsTrue();
      await Assert.That(SemVerComparer.TryCompare("1.2.3", "1.2.3", out var c6) && c6 == 0).IsTrue();
      await Assert.That(SemVerComparer.TryCompare("1.x.0", "1.0.0", out _)).IsFalse();
      await Assert.That(SemVerComparer.TryCompare("1.0.x", "1.0.0", out _)).IsFalse();
      await Assert.That(SemVerComparer.TryCompare("1.0.0", "bad", out _)).IsFalse();
   }

   [Test]
   public async Task RuleOperatorsHandleEmptySetsNonNumericValuesAndEmptyStrings()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(new FlagDefinition
      {
         Key = "edge.ops",
         ValueKind = FlagValueKind.String,
         Enabled = true,
         OffValue = "off",
         FallthroughValue = "none",
         Rules =
         [
            new FlagRule { Id = "empty-in", ServeValue = "bad1", Conditions = [new FlagCondition { Attribute = "a", Operator = FlagRuleOperator.In, Values = [] }] },
            new FlagRule { Id = "null-in", ServeValue = "bad2", Conditions = [new FlagCondition { Attribute = "a", Operator = FlagRuleOperator.In, Values = null }] },
            new FlagRule { Id = "bad-num", ServeValue = "bad3", Conditions = [FlagCondition.GreaterThan("a", "10")] },
            new FlagRule { Id = "bad-sv", ServeValue = "bad4", Conditions = [FlagCondition.SemVerBelow("a", "2.0.0")] },
            new FlagRule { Id = "empty-exists", ServeValue = "bad5", Conditions = [FlagCondition.Exists("emptyAttr")] },
            new FlagRule { Id = "empty-notin", ServeValue = "matched-safe", Conditions = [new FlagCondition { Attribute = "a", Operator = FlagRuleOperator.NotIn, Values = [] }] }
         ]
      });

      var ctx = new FlagContext
      {
         UserId = "u-1",
         Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
         {
            ["a"] = "not-a-number",
            ["emptyAttr"] = ""
         }
      };

      var eval = evaluator.EvaluateString("edge.ops", "def", ctx);
      await Assert.That(eval.Value).IsEqualTo("matched-safe");
      await Assert.That(eval.RuleId).IsEqualTo("empty-notin");
   }

   [Test]
   public async Task FallthroughRolloutsBoundaryBasisPointsAndVariantFallbackWork()
   {
      var bucketer = new ConstantBucketer { BucketValue = 5000 };
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store, bucketer: bucketer);

      await store.SetAsync(new FlagDefinition
      {
         Key = "roll.zero",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         FallthroughRolloutBasisPoints = 0
      });

      await store.SetAsync(new FlagDefinition
      {
         Key = "roll.full",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         FallthroughRolloutBasisPoints = 10_000
      });

      await store.SetAsync(new FlagDefinition
      {
         Key = "roll.partial",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         FallthroughRolloutBasisPoints = 4000
      });

      await store.SetAsync(new FlagDefinition
      {
         Key = "variants.gap",
         ValueKind = FlagValueKind.String,
         Enabled = true,
         OffValue = "fallback-off",
         FallthroughValue = "unused",
         FallthroughVariants =
         [
            new FlagVariantWeight { VariantKey = "v1", Value = "val1", WeightBasisPoints = 3000 }
         ]
      });

      var ctx = FlagContext.ForUser("u-1");

      await Assert.That(evaluator.EvaluateBool("roll.zero", false, ctx).Value).IsFalse();
      await Assert.That(evaluator.EvaluateBool("roll.full", false, ctx).Value).IsTrue();
      await Assert.That(evaluator.EvaluateBool("roll.partial", false, ctx).Value).IsFalse();
      await Assert.That(evaluator.EvaluateBool("roll.partial", false, FlagContext.Empty).Value).IsFalse();

      bucketer.BucketValue = 2000;
      await Assert.That(evaluator.EvaluateBool("roll.partial", false, ctx).Value).IsTrue();

      bucketer.BucketValue = 8000;
      var gapEval = evaluator.EvaluateString("variants.gap", "def", ctx);
      await Assert.That(gapEval.Value).IsEqualTo("fallback-off");
      await Assert.That(gapEval.VariantKey).IsEqualTo("off");
   }

   [Test]
   public async Task SlowPathTypedEvaluatorsWorkWithTargetingRulesForEveryValueKind()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);
      var ctx = FlagContext.ForTenant("vip");
      var cond = FlagCondition.Equal("tenantId", "vip");
      var expectedTs = TimeSpan.FromSeconds(42);
      var expectedDto = new DateTimeOffset(2028, 1, 2, 3, 4, 5, TimeSpan.Zero);

      await store.SetAsync(new FlagDefinition { Key = "r.bool", ValueKind = FlagValueKind.Boolean, Enabled = true, FallthroughValue = FlagValue.False, Rules = [new FlagRule { Id = "r", ServeValue = FlagValue.True, Conditions = [cond] }] });
      await store.SetAsync(new FlagDefinition { Key = "r.int", ValueKind = FlagValueKind.Int32, Enabled = true, FallthroughValue = FlagValue.FromInt32(1), Rules = [new FlagRule { Id = "r", ServeValue = FlagValue.FromInt32(99), Conditions = [cond] }] });
      await store.SetAsync(new FlagDefinition { Key = "r.long", ValueKind = FlagValueKind.Int64, Enabled = true, FallthroughValue = FlagValue.FromInt64(1L), Rules = [new FlagRule { Id = "r", ServeValue = FlagValue.FromInt64(999_000_000_000L), Conditions = [cond] }] });
      await store.SetAsync(new FlagDefinition { Key = "r.double", ValueKind = FlagValueKind.Double, Enabled = true, FallthroughValue = FlagValue.FromDouble(1d), Rules = [new FlagRule { Id = "r", ServeValue = FlagValue.FromDouble(4.5d), Conditions = [cond] }] });
      await store.SetAsync(new FlagDefinition { Key = "r.dec", ValueKind = FlagValueKind.Decimal, Enabled = true, FallthroughValue = FlagValue.FromDecimal(1m), Rules = [new FlagRule { Id = "r", ServeValue = FlagValue.FromDecimal(0.1234m), Conditions = [cond] }] });
      await store.SetAsync(new FlagDefinition { Key = "r.str", ValueKind = FlagValueKind.String, Enabled = true, FallthroughValue = FlagValue.FromString("a"), Rules = [new FlagRule { Id = "r", ServeValue = FlagValue.FromString("vip-str"), Conditions = [cond] }] });
      await store.SetAsync(new FlagDefinition { Key = "r.ts", ValueKind = FlagValueKind.TimeSpan, Enabled = true, FallthroughValue = FlagValue.FromTimeSpan(TimeSpan.Zero), Rules = [new FlagRule { Id = "r", ServeValue = FlagValue.FromTimeSpan(expectedTs), Conditions = [cond] }] });
      await store.SetAsync(new FlagDefinition { Key = "r.dto", ValueKind = FlagValueKind.DateTimeOffset, Enabled = true, FallthroughValue = FlagValue.FromDateTimeOffset(DateTimeOffset.UnixEpoch), Rules = [new FlagRule { Id = "r", ServeValue = FlagValue.FromDateTimeOffset(expectedDto), Conditions = [cond] }] });
      await store.SetAsync(new FlagDefinition { Key = "r.json", ValueKind = FlagValueKind.Json, Enabled = true, FallthroughValue = FlagValue.FromJson("{}"), Rules = [new FlagRule { Id = "r", ServeValue = FlagValue.FromJson("{\"vip\":true}"), Conditions = [cond] }] });

      await Assert.That(evaluator.EvaluateBool("r.bool", false, ctx).Value).IsTrue();
      await Assert.That(evaluator.EvaluateInt32("r.int", 0, ctx).Value).IsEqualTo(99);
      await Assert.That(evaluator.EvaluateInt64("r.long", 0L, ctx).Value).IsEqualTo(999_000_000_000L);
      await Assert.That(evaluator.EvaluateDouble("r.double", 0d, ctx).Value).IsEqualTo(4.5d);
      await Assert.That(evaluator.EvaluateDecimal("r.dec", 0m, ctx).Value).IsEqualTo(0.1234m);
      await Assert.That(evaluator.EvaluateString("r.str", "", ctx).Value).IsEqualTo("vip-str");
      await Assert.That(evaluator.EvaluateTimeSpan("r.ts", TimeSpan.Zero, ctx).Value).IsEqualTo(expectedTs);
      await Assert.That(evaluator.EvaluateDateTimeOffset("r.dto", DateTimeOffset.UnixEpoch, ctx).Value).IsEqualTo(expectedDto);
      await Assert.That(evaluator.EvaluateJson("r.json", "{}", ctx).Value).IsEqualTo("{\"vip\":true}");
   }

   [Test]
   public async Task JsonCodecSupportsBarePrimitiveValuesUnknownFieldsAndOversizedBuffers()
   {
      var bareJson = """
         {
            "key": "bare.dec",
            "namespace": "prod",
            "valueKind": "Decimal",
            "enabled": true,
            "fallthroughValue": 12.75,
            "unknownFutureField": { "nested": [1, 2, 3] },
            "version": 3,
         }
         """;

      var ok = FlagJsonCodec.TryDeserializeDefinition(Encoding.UTF8.GetBytes(bareJson), out var def);

      await Assert.That(ok).IsTrue();
      await Assert.That(def).IsNotNull();
      await Assert.That(def!.FallthroughValue).IsEqualTo(FlagValue.FromDecimal(12.75m));
      await Assert.That(def.Version).IsEqualTo(3);

      var hugePayload = new string('x', 150_000);
      var hugeDef = FlagDefinition.CreateValue("huge.str", FlagValue.FromString(hugePayload));
      var hugeBytes = FlagJsonCodec.SerializeDefinition(hugeDef, indented: false);
      var hugeOk = FlagJsonCodec.TryDeserializeDefinition(hugeBytes, out var parsedHuge);

      await Assert.That(hugeOk).IsTrue();
      await Assert.That(parsedHuge!.FallthroughValue.TryGetString(out var s) && s.Length == 150_000).IsTrue();
   }
}
