using System.Collections.Frozen;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Tests;

public sealed class FlagContextAndModelsTests
{
   [Test]
   public async Task FlagContextResolvesBuiltInAndCustomAttributesWithoutCaseSensitivity()
   {
      var baseCtx = new FlagContext
      {
         UserId = "u-1",
         TenantId = "t-9",
         Environment = "prod",
         Region = "eu-central",
         AppVersion = "3.1.0",
         SessionId = "s-7"
      };

      var ctx = baseCtx.WithAttribute("plan", "enterprise");

      await Assert.That(ctx.TryGetAttribute("USERID", out var u) && u.SequenceEqual("u-1")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("tenantId", out var t) && t.SequenceEqual("t-9")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("env", out var e) && e.SequenceEqual("prod")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("environment", out var e2) && e2.SequenceEqual("prod")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("region", out var r) && r.SequenceEqual("eu-central")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("version", out var v) && v.SequenceEqual("3.1.0")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("sessionId", out var s) && s.SequenceEqual("s-7")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("PLAN", out var p) && p.SequenceEqual("enterprise")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("missing", out _)).IsFalse();

      await Assert.That(ctx.ResolveBucketKey("plan").SequenceEqual("enterprise")).IsTrue();
      await Assert.That(ctx.ResolveBucketKey("missing").SequenceEqual("u-1")).IsTrue();
      await Assert.That(FlagContext.ForTenant("t-2").ResolveBucketKey("userId").SequenceEqual("t-2")).IsTrue();
   }

   [Test]
   public async Task FlagConditionFactoriesCreateAllOperators()
   {
      FlagCondition[] all =
      [
         FlagCondition.Equal("a", "1"),
         FlagCondition.NotEqual("a", "2"),
         FlagCondition.InSet("a", ["1", "2"]),
         FlagCondition.NotInSet("a", ["3"]),
         FlagCondition.StartsWith("a", "pre"),
         FlagCondition.EndsWith("a", "suf"),
         FlagCondition.Contains("a", "mid"),
         FlagCondition.GreaterThan("n", "1"),
         FlagCondition.GreaterThanOrEqual("n", "2"),
         FlagCondition.LessThan("n", "9"),
         FlagCondition.LessThanOrEqual("n", "10"),
         FlagCondition.SemVerAtLeast("v", "1.0.0"),
         FlagCondition.SemVerBelow("v", "2.0.0"),
         FlagCondition.Exists("x"),
         FlagCondition.NotExists("y")
      ];

      var distinctOps = all.Select(static c => c.Operator).Distinct().Count();
      await Assert.That(distinctOps).IsEqualTo(15);
   }

   [Test]
   public async Task ScheduleWindowAndDefinitionMutatorsWorkCorrectly()
   {
      var start = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
      var end = new DateTimeOffset(2026, 6, 1, 14, 0, 0, TimeSpan.Zero);
      var window = new FlagScheduleWindow(start, end);

      await Assert.That(window.IsActiveAt(start.AddSeconds(-1))).IsFalse();
      await Assert.That(window.IsActiveAt(start)).IsTrue();
      await Assert.That(window.IsActiveAt(end.AddSeconds(-1))).IsTrue();
      await Assert.That(window.IsActiveAt(end)).IsFalse();

      var def = FlagDefinition.CreateBoolean("feat.alpha", enabled: true);

      await Assert.That(def.IsFastFallthrough).IsTrue();

      var disabled = def.WithEnabled(false);
      await Assert.That(disabled.Enabled).IsFalse();
      await Assert.That(disabled.IsFastFallthrough).IsFalse();

      var rolled = def.WithRolloutPercentage(150d);
      await Assert.That(rolled.FallthroughRolloutBasisPoints).IsEqualTo(10_000);

      var ruled = def.WithRules([new FlagRule { Id = "r1", ServeValue = FlagValue.True }]);
      await Assert.That(ruled.Rules.Count).IsEqualTo(1);
      await Assert.That(ruled.IsFastFallthrough).IsFalse();

      var snap = new FlagSnapshot(
         1,
         false,
         new Dictionary<string, FlagDefinition>(StringComparer.Ordinal) { ["feat.alpha"] = def }.ToFrozenDictionary(StringComparer.Ordinal),
         start);

      await Assert.That(snap.TryGet("feat.alpha".AsSpan(), out var found) && found is not null).IsTrue();
      await Assert.That(snap.Count).IsEqualTo(1);
   }

   [Test]
   public async Task FlagContextResolvesAttributesWithCustomDictionaryComparer()
   {
      var attributes = new Dictionary<string, string>(new TrimmingStringComparer())
      {
         ["plan"] = "enterprise",
         ["tier"] = "gold"
      };

      var ctx = new FlagContext
      {
         UserId = "u-10",
         Attributes = attributes
      };

      await Assert.That(ctx.TryGetAttribute("PLAN", out var plan) && plan.SequenceEqual("enterprise")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("tier", out var tier) && tier.SequenceEqual("gold")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("missing", out _)).IsFalse();
   }

   [Test]
   public async Task FlagContextResolvesWellKnownKeysAddedViaWithAttributeWhenPropertyIsUnset()
   {
      var ctx = FlagContext.ForUser("u-10")
         .WithAttribute("region", "eu-central")
         .WithAttribute("env", "staging")
         .WithAttribute("version", "2.4.0");

      await Assert.That(ctx.TryGetAttribute("region", out var region) && region.SequenceEqual("eu-central")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("env", out var env) && env.SequenceEqual("staging")).IsTrue();
      await Assert.That(ctx.TryGetAttribute("version", out var version) && version.SequenceEqual("2.4.0")).IsTrue();
   }
}
