using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Tests;

public sealed class FlagValueEdgeCaseTests
{
   [Test]
   public async Task WrongKindExtractorsFailClosedForEveryValueType()
   {
      var none = FlagValue.None;
      var flagBool = FlagValue.True;
      var flagInt = FlagValue.FromInt32(7);
      var flagLongMax = FlagValue.FromInt64(long.MaxValue);
      var flagDouble = FlagValue.FromDouble(2.5d);
      var flagDec = FlagValue.FromDecimal(9.99m);
      var flagStr = FlagValue.FromString("not-numeric");
      var flagTs = FlagValue.FromTimeSpan(TimeSpan.FromMinutes(1));
      var flagDto = FlagValue.FromDateTimeOffset(new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.FromHours(2)));
      var flagJson = FlagValue.FromJson("{\"Provider\":\"adyen\",\"MaxRetries\":2}");

      await Assert.That(none.TryGetBoolean(out _)).IsFalse();
      await Assert.That(none.TryGetInt32(out _)).IsFalse();
      await Assert.That(none.TryGetInt64(out _)).IsFalse();
      await Assert.That(none.TryGetDouble(out _)).IsFalse();
      await Assert.That(none.TryGetDecimal(out _)).IsFalse();
      await Assert.That(none.TryGetString(out _)).IsFalse();
      await Assert.That(none.TryGetTimeSpan(out _)).IsFalse();
      await Assert.That(none.TryGetDateTimeOffset(out _)).IsFalse();
      await Assert.That(none.TryGetJson(out _)).IsFalse();
      await Assert.That(none.ToInvariantString()).IsEqualTo(string.Empty);
      await Assert.That(none.GetHashCode()).IsEqualTo(0);

      await Assert.That(flagBool.TryGetInt32(out _)).IsFalse();
      await Assert.That(flagInt.TryGetBoolean(out _)).IsFalse();
      await Assert.That(flagLongMax.TryGetInt32(out _)).IsFalse();
      await Assert.That(flagDouble.TryGetInt64(out _)).IsFalse();
      await Assert.That(flagDouble.TryGetDecimal(out _)).IsFalse();
      await Assert.That(flagDec.TryGetDouble(out var decAsDbl) && Math.Abs(decAsDbl - 9.99d) < 0.0001d).IsTrue();
      await Assert.That(flagStr.TryGetDecimal(out _)).IsFalse();
      await Assert.That(flagStr.TryGetTimeSpan(out _)).IsFalse();
      await Assert.That(flagStr.TryGetDateTimeOffset(out _)).IsFalse();
      await Assert.That(flagTs.TryGetInt64(out _)).IsFalse();
      await Assert.That(flagDto.TryGetDateTimeOffset(out var utcDto) && utcDto.Offset == TimeSpan.Zero && utcDto.Hour == 22).IsTrue();
      await Assert.That(flagJson.TryGetString(out _)).IsFalse();
      await Assert.That(flagJson.TryGetJson(out var rawJson) && rawJson.Contains("adyen", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task EqualityAndObjectComparisonCoverAllKinds()
   {
      FlagValue[] distinct =
      [
         FlagValue.None,
         FlagValue.True,
         FlagValue.False,
         FlagValue.FromInt32(1),
         FlagValue.FromInt64(1L),
         FlagValue.FromDouble(1.0d),
         FlagValue.FromDecimal(1.0m),
         FlagValue.FromString("1"),
         FlagValue.FromTimeSpan(TimeSpan.FromTicks(1)),
         FlagValue.FromDateTimeOffset(new DateTimeOffset(1, TimeSpan.Zero)),
         FlagValue.FromJson("{\"x\":1}")
      ];

      for (var i = 0; i < distinct.Length; i++)
      {
         await Assert.That(distinct[i].Equals((object)distinct[i])).IsTrue();
         await Assert.That(distinct[i].Equals("not-a-flag-value")).IsFalse();
         await Assert.That(distinct[i].ToString()).IsEqualTo(distinct[i].ToInvariantString());

         for (var j = 0; j < distinct.Length; j++)
         {
            if (i != j)
            {
               await Assert.That(distinct[i] != distinct[j]).IsTrue();
            }
         }
      }

      var jsonA = FlagValue.FromJson("{\"a\":1}");
      var jsonB = FlagValue.FromJson("{\"a\":1}");
      await Assert.That(jsonA == jsonB).IsTrue();
      await Assert.That(jsonA.GetHashCode()).IsEqualTo(jsonB.GetHashCode());

      var tsA = FlagValue.FromTimeSpan(TimeSpan.FromSeconds(30));
      var tsB = FlagValue.FromTimeSpan(TimeSpan.FromSeconds(30));
      await Assert.That(tsA == tsB).IsTrue();
      await Assert.That(tsA.GetHashCode()).IsEqualTo(tsB.GetHashCode());
   }

   [Test]
   public async Task ContextModelsDescriptorsAndScheduleBoundariesBehaveDeterministically()
   {
      var customDictCtx = new FlagContext
      {
         SessionId = "sess-9",
         Attributes = new CustomReadOnlyAttributes(("tier", "gold"))
      };

      await Assert.That(customDictCtx.TryGetAttribute("tier", out var tier) && tier.SequenceEqual("gold")).IsTrue();
      await Assert.That(customDictCtx.ResolveBucketKey("missing").SequenceEqual("sess-9")).IsTrue();
      await Assert.That(FlagContext.Empty.ResolveBucketKey("userId").IsEmpty).IsTrue();
      await Assert.That(FlagContext.ForUser("u-5", "t-5").TenantId).IsEqualTo("t-5");

      var openWindow = new FlagScheduleWindow(null, null);
      var startOnly = new FlagScheduleWindow(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), null);
      var endOnly = new FlagScheduleWindow(null, new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
      var probe = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

      await Assert.That(openWindow.IsActiveAt(probe)).IsTrue();
      await Assert.That(startOnly.IsActiveAt(probe)).IsTrue();
      await Assert.That(startOnly.IsActiveAt(probe.AddDays(-1))).IsFalse();
      await Assert.That(endOnly.IsActiveAt(probe)).IsTrue();
      await Assert.That(endOnly.IsActiveAt(probe.AddDays(1))).IsFalse();

      var featureDesc = new FlagDescriptor
      {
         Key = "f.toggle",
         ValueKind = FlagValueKind.Boolean,
         DefaultValue = FlagValue.False,
         IsLiveConfig = false
      };

      var configBoolDesc = new FlagDescriptor
      {
         Key = "c.toggle",
         ValueKind = FlagValueKind.Boolean,
         DefaultValue = FlagValue.False,
         IsLiveConfig = true
      };

      var fDef = featureDesc.ToDefaultDefinition();
      var cDef = configBoolDesc.ToDefaultDefinition();

      await Assert.That(fDef.Enabled).IsFalse();
      await Assert.That(fDef.FallthroughValue).IsEqualTo(FlagValue.True);
      await Assert.That(cDef.Enabled).IsTrue();
      await Assert.That(cDef.FallthroughValue).IsEqualTo(FlagValue.False);

      var negativeRollout = fDef.WithRolloutPercentage(-10d);
      await Assert.That(negativeRollout.FallthroughRolloutBasisPoints).IsEqualTo(0);
      await Assert.That(negativeRollout.Enabled).IsFalse();

      var clearedRollout = fDef.WithRolloutPercentage(50d).WithEnabled(true, clearFallthroughRollout: true);
      await Assert.That(clearedRollout.FallthroughRolloutBasisPoints).IsNull();

      var killEval = new FlagEvaluation<bool>("k", false, FlagEvaluationReason.GlobalKillSwitch);
      var normalEval = new FlagEvaluation<bool>("k", true, FlagEvaluationReason.Fallthrough);

      await Assert.That(killEval.IsKillSwitch).IsTrue();
      await Assert.That(normalEval.IsKillSwitch).IsFalse();
      await Assert.That(FlagSnapshot.Empty.Count).IsEqualTo(0);
      await Assert.That(FlagSnapshot.Empty.TryGet("x".AsSpan(), out _)).IsFalse();
      await Assert.That(FlagMutationContext.Local.Source).IsEqualTo("local");
   }
}
