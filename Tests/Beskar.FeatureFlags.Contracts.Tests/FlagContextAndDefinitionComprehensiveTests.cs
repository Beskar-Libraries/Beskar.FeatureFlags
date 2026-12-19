using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Tests;

public sealed class FlagContextAndDefinitionComprehensiveTests
{
   [Test]
   [Arguments("userId", "u-1")]
   [Arguments("USERID", "u-1")]
   [Arguments("tenantId", "t-1")]
   [Arguments("TENANTID", "t-1")]
   [Arguments("env", "prod")]
   [Arguments("ENV", "prod")]
   [Arguments("environment", "prod")]
   [Arguments("ENVIRONMENT", "prod")]
   [Arguments("region", "eu-west")]
   [Arguments("REGION", "eu-west")]
   [Arguments("version", "4.2.0")]
   [Arguments("VERSION", "4.2.0")]
   [Arguments("appVersion", "4.2.0")]
   [Arguments("APPVERSION", "4.2.0")]
   [Arguments("sessionId", "s-99")]
   [Arguments("SESSIONID", "s-99")]
   public async Task TryGetAttributeResolvesWellKnownPropertiesCaseInsensitively(string key, string expected)
   {
      var ctx = new FlagContext
      {
         UserId = "u-1",
         TenantId = "t-1",
         Environment = "prod",
         Region = "eu-west",
         AppVersion = "4.2.0",
         SessionId = "s-99"
      };

      var matched = ctx.TryGetAttribute(key.AsSpan(), out var actual)
         && actual.SequenceEqual(expected.AsSpan());

      await Assert.That(matched).IsTrue();
   }

   [Test]
   [Arguments("userId", "userId", "attr-u")]
   [Arguments("tenantId", "tenantId", "attr-t")]
   [Arguments("env", "environment", "attr-env")]
   [Arguments("environment", "env", "attr-env2")]
   [Arguments("region", "REGION", "attr-reg")]
   [Arguments("version", "appVersion", "3.0.0")]
   [Arguments("appVersion", "version", "3.1.0")]
   [Arguments("sessionId", "SESSIONID", "attr-sess")]
   public async Task TryGetAttributeFallsBackToAttributesIncludingAliasesWhenPropertiesUnset(
      string setKey,
      string queryKey,
      string expected)
   {
      var ctx = FlagContext.Empty.WithAttribute(setKey, expected);

      var matched = ctx.TryGetAttribute(queryKey.AsSpan(), out var actual)
         && actual.SequenceEqual(expected.AsSpan());

      await Assert.That(matched).IsTrue();
   }

   [Test]
   public async Task ExplicitPropertyTakesPrecedenceOverSameNamedAttributeAndWithAttributeIsImmutable()
   {
      var original = new FlagContext
      {
         UserId = "prop-user",
         TenantId = "prop-tenant",
         Environment = "prod",
         Region = "us-east",
         AppVersion = "1.0.0",
         SessionId = "sess-1"
      };

      var enriched = original
         .WithAttribute("region", "shadowed-region")
         .WithAttribute("plan", "enterprise");

      await Assert.That(original.TryGetAttribute("plan", out _)).IsFalse();
      await Assert.That(enriched.TryGetAttribute("plan", out var plan) && plan.SequenceEqual("enterprise")).IsTrue();
      await Assert.That(enriched.TryGetAttribute("region", out var region) && region.SequenceEqual("us-east")).IsTrue();
      await Assert.That(enriched.UserId).IsEqualTo("prop-user");
      await Assert.That(enriched.TenantId).IsEqualTo("prop-tenant");
      await Assert.That(enriched.Environment).IsEqualTo("prod");
      await Assert.That(enriched.AppVersion).IsEqualTo("1.0.0");
      await Assert.That(enriched.SessionId).IsEqualTo("sess-1");
   }

   [Test]
   [Arguments("")]
   [Arguments("   ")]
   public async Task WithAttributeRejectsNullOrWhitespaceKeys(string invalidKey)
   {
      await Assert.That(() => FlagContext.Empty.WithAttribute(invalidKey, "val")).Throws<ArgumentException>();
      await Assert.That(() => FlagContext.Empty.WithAttribute(null!, "val")).Throws<ArgumentNullException>();
   }

   [Test]
   [Arguments("plan", "u-1", "t-1", "s-1", "ent", "ent")]
   [Arguments("missing", "u-1", "t-1", "s-1", "ent", "u-1")]
   [Arguments("missing", null, "t-1", "s-1", "ent", "t-1")]
   [Arguments("missing", null, null, "s-1", "ent", "s-1")]
   [Arguments("missing", null, null, null, "ent", "")]
   [Arguments("", "u-1", "t-1", "s-1", "ent", "u-1")]
   [Arguments("tenantId", "u-1", "t-1", "s-1", null, "t-1")]
   [Arguments("sessionId", "u-1", "t-1", "s-1", null, "s-1")]
   public async Task ResolveBucketKeyFollowsExpectedFallbackOrder(
      string preferred,
      string? userId,
      string? tenantId,
      string? sessionId,
      string? planAttr,
      string expected)
   {
      var ctx = new FlagContext
      {
         UserId = userId,
         TenantId = tenantId,
         SessionId = sessionId,
         Attributes = planAttr is not null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["plan"] = planAttr }
            : null
      };

      var resolved = ctx.ResolveBucketKey(preferred.AsSpan());
      await Assert.That(resolved.SequenceEqual(expected.AsSpan())).IsTrue();
   }

   [Test]
   [Arguments(-1, 10, -2, false)]
   [Arguments(-1, 10, -1, true)]
   [Arguments(-1, 10, 0, true)]
   [Arguments(-1, 10, 9, true)]
   [Arguments(-1, 10, 10, false)]
   [Arguments(-1, 10, 11, false)]
   [Arguments(5, 5, 5, false)]
   [Arguments(10, 2, 5, false)]
   public async Task ScheduleWindowBoundariesAreInclusiveStartAndExclusiveEnd(
      int startOffsetSec,
      int endOffsetSec,
      int probeOffsetSec,
      bool expectedActive)
   {
      var anchor = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
      var window = new FlagScheduleWindow(anchor.AddSeconds(startOffsetSec), anchor.AddSeconds(endOffsetSec));

      await Assert.That(window.IsActiveAt(anchor.AddSeconds(probeOffsetSec))).IsEqualTo(expectedActive);
   }

   [Test]
   public async Task ScheduleWindowHandlesNonUtcOffsetsCorrectly()
   {
      var utcStart = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
      var utcEnd = new DateTimeOffset(2026, 6, 1, 14, 0, 0, TimeSpan.Zero);
      var window = new FlagScheduleWindow(utcStart, utcEnd);

      var sameInstantPlusTwo = new DateTimeOffset(2026, 6, 1, 14, 0, 0, TimeSpan.FromHours(2));
      var endInstantMinusFour = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.FromHours(-4));

      await Assert.That(window.IsActiveAt(sameInstantPlusTwo)).IsTrue();
      await Assert.That(window.IsActiveAt(endInstantMinusFour)).IsFalse();
   }

   [Test]
   [Arguments(-50.0d, 0, false)]
   [Arguments(-0.001d, 0, false)]
   [Arguments(0.0d, 0, false)]
   [Arguments(0.004d, 0, false)]
   [Arguments(0.005d, 1, true)]
   [Arguments(0.01d, 1, true)]
   [Arguments(12.345d, 1235, true)]
   [Arguments(25.0d, 2500, true)]
   [Arguments(50.0d, 5000, true)]
   [Arguments(99.995d, 10000, true)]
   [Arguments(100.0d, 10000, true)]
   [Arguments(250.0d, 10000, true)]
   [Arguments(double.PositiveInfinity, 10000, true)]
   [Arguments(double.NegativeInfinity, 0, false)]
   public async Task WithRolloutPercentageClampsRoundsAndClearsVariants(
      double percentage,
      int expectedBasisPoints,
      bool expectedEnabled)
   {
      var baseDef = new FlagDefinition
      {
         Key = "rollout.test",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         FallthroughValue = FlagValue.True,
         OffValue = FlagValue.False,
         FallthroughVariants = [new FlagVariantWeight { VariantKey = "v1", Value = FlagValue.True, WeightBasisPoints = 10000 }]
      };

      var updated = baseDef.WithRolloutPercentage(percentage, "tenantId");

      await Assert.That(updated.FallthroughRolloutBasisPoints).IsEqualTo(expectedBasisPoints);
      await Assert.That(updated.Enabled).IsEqualTo(expectedEnabled);
      await Assert.That(updated.FallthroughVariants).IsNull();
      await Assert.That(updated.BucketAttribute).IsEqualTo("tenantId");
   }

   [Test]
   [Arguments(false, false, false, false, false, false, false, true)]
   [Arguments(true, false, false, false, false, false, false, false)]
   [Arguments(false, true, false, false, false, false, false, false)]
   [Arguments(false, false, true, false, false, false, false, false)]
   [Arguments(false, false, false, true, false, false, false, false)]
   [Arguments(false, false, false, false, true, false, false, false)]
   [Arguments(false, false, false, false, false, true, false, false)]
   [Arguments(false, false, false, false, false, false, true, false)]
   public async Task IsFastFallthroughIsFalseWheneverAnyDynamicFeatureIsConfigured(
      bool killSwitchActive,
      bool disabled,
      bool hasSchedule,
      bool hasPrereq,
      bool hasRule,
      bool hasRollout,
      bool hasVariants,
      bool expectedFast)
   {
      var def = new FlagDefinition
      {
         Key = "fast.check",
         ValueKind = FlagValueKind.Boolean,
         Enabled = !disabled,
         KillSwitchActive = killSwitchActive,
         FallthroughValue = FlagValue.True,
         Schedule = hasSchedule ? new FlagScheduleWindow(null, null) : null,
         Prerequisites = hasPrereq ? [new FlagPrerequisite { FlagKey = "p", ExpectedValue = FlagValue.True }] : [],
         Rules = hasRule ? [new FlagRule { Id = "r", ServeValue = FlagValue.True }] : [],
         FallthroughRolloutBasisPoints = hasRollout ? 5000 : null,
         FallthroughVariants = hasVariants
            ? [new FlagVariantWeight { VariantKey = "v", Value = FlagValue.True, WeightBasisPoints = 10000 }]
            : null
      };

      await Assert.That(def.IsFastFallthrough).IsEqualTo(expectedFast);
   }

   [Test]
   [Arguments(FlagValueKind.Boolean, false)]
   [Arguments(FlagValueKind.Boolean, true)]
   [Arguments(FlagValueKind.Int32, false)]
   [Arguments(FlagValueKind.Int32, true)]
   [Arguments(FlagValueKind.Int64, true)]
   [Arguments(FlagValueKind.Double, true)]
   [Arguments(FlagValueKind.Decimal, true)]
   [Arguments(FlagValueKind.String, true)]
   [Arguments(FlagValueKind.TimeSpan, true)]
   [Arguments(FlagValueKind.DateTimeOffset, true)]
   [Arguments(FlagValueKind.Json, true)]
   public async Task FlagDescriptorToDefaultDefinitionProducesSafeKillSwitchAndDefaults(
      FlagValueKind kind,
      bool isLiveConfig)
   {
      var defaultValue = kind switch
      {
         FlagValueKind.Boolean => FlagValue.True,
         FlagValueKind.Int32 => FlagValue.FromInt32(10),
         FlagValueKind.Int64 => FlagValue.FromInt64(100L),
         FlagValueKind.Double => FlagValue.FromDouble(0.5d),
         FlagValueKind.Decimal => FlagValue.FromDecimal(1.25m),
         FlagValueKind.String => FlagValue.FromString("abc"),
         FlagValueKind.TimeSpan => FlagValue.FromTimeSpan(TimeSpan.FromSeconds(5)),
         FlagValueKind.DateTimeOffset => FlagValue.FromDateTimeOffset(DateTimeOffset.UnixEpoch),
         FlagValueKind.Json => FlagValue.FromJson("{\"x\":1}"),
         _ => FlagValue.None
      };

      var descriptor = new FlagDescriptor
      {
         Key = "desc.key",
         Namespace = "prod",
         ValueKind = kind,
         DefaultValue = defaultValue,
         IsLiveConfig = isLiveConfig,
         BucketAttribute = "tenantId",
         Description = "Sample",
         Tags = ["t1", "t2"]
      };

      var def = descriptor.ToDefaultDefinition();

      await Assert.That(def.Key).IsEqualTo("desc.key");
      await Assert.That(def.Namespace).IsEqualTo("prod");
      await Assert.That(def.ValueKind).IsEqualTo(kind);
      await Assert.That(def.BucketAttribute).IsEqualTo("tenantId");
      await Assert.That(def.Tags.Count).IsEqualTo(2);

      if (kind == FlagValueKind.Boolean && !isLiveConfig)
      {
         await Assert.That(def.Enabled).IsTrue();
         await Assert.That(def.KillSwitchValue).IsEqualTo(FlagValue.False);
         await Assert.That(def.OffValue).IsEqualTo(FlagValue.False);
         await Assert.That(def.FallthroughValue).IsEqualTo(FlagValue.True);
      }
      else
      {
         await Assert.That(def.Enabled).IsTrue();
         await Assert.That(def.KillSwitchValue).IsEqualTo(defaultValue);
         await Assert.That(def.OffValue).IsEqualTo(defaultValue);
         await Assert.That(def.FallthroughValue).IsEqualTo(defaultValue);
      }
   }

   [Test]
   public async Task DefinitionMutatorsPreserveMetadataAndClearFallthroughOnFallthroughUpdate()
   {
      var ts = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
      var original = FlagDefinition.CreateValue("cfg.limit", FlagValue.FromInt32(10), FlagValue.FromInt32(1), "billing", "tenantId", "Limit")
         .WithRolloutPercentage(50d)
         .WithStamp(4, ts, "alice");

      var replaced = original.WithFallthroughValue(FlagValue.FromInt32(25), enabled: true);

      await Assert.That(replaced.Key).IsEqualTo("cfg.limit");
      await Assert.That(replaced.Namespace).IsEqualTo("billing");
      await Assert.That(replaced.Version).IsEqualTo(4);
      await Assert.That(replaced.UpdatedAtUtc).IsEqualTo(ts);
      await Assert.That(replaced.UpdatedBy).IsEqualTo("alice");
      await Assert.That(replaced.FallthroughValue).IsEqualTo(FlagValue.FromInt32(25));
      await Assert.That(replaced.FallthroughRolloutBasisPoints).IsNull();
      await Assert.That(replaced.FallthroughVariants).IsNull();
      await Assert.That(replaced.OffValue).IsEqualTo(FlagValue.FromInt32(1));
   }
}
