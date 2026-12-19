using System.Globalization;
using System.Text;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Serialization;
using Beskar.FeatureFlags.Stores;

namespace Beskar.FeatureFlags.Tests;

public sealed class FlagJsonCodecComprehensiveTests
{
   [Test]
   [Arguments("""{"key":123,"enabled":true}""")]
   [Arguments("""{"key":true,"enabled":true}""")]
   [Arguments("""{"key":{},"enabled":true}""")]
   [Arguments("""{"key":[],"enabled":true}""")]
   [Arguments("""{"key":"","enabled":true}""")]
   [Arguments("""{"key":"   ","enabled":true}""")]
   [Arguments("""{"enabled":true}""")]
   [Arguments("""{"key":"f","version":1.5}""")]
   [Arguments("""{"key":"f","version":"abc"}""")]
   [Arguments("""{"key":"f","version":99999999999999999999999}""")]
   [Arguments("""{"key":"f","version":{}}""")]
   [Arguments("""{"key":"f","fallthroughRolloutBasisPoints":12.5}""")]
   [Arguments("""{"key":"f","fallthroughRolloutBasisPoints":"50"}""")]
   [Arguments("""{"key":"f","fallthroughRolloutBasisPoints":99999999999}""")]
   [Arguments("""{"key":"f","enabled":"true"}""")]
   [Arguments("""{"key":"f","enabled":{}}""")]
   [Arguments("""{"key":"f","killSwitchActive":1}""")]
   [Arguments("""{"key":"f","namespace":42}""")]
   [Arguments("""{"key":"f","valueKind":7}""")]
   [Arguments("""{"key":"f","description":[]}""")]
   [Arguments("""{"key":"f","updatedBy":99}""")]
   [Arguments("""{"key":"f","updatedAtUtc":12345}""")]
   [Arguments("""[]""")]
   [Arguments("""123""")]
   [Arguments(""""just-a-string"""")]
   [Arguments("""null""")]
   [Arguments("""{""")]
   [Arguments("""{"key":"f","enabled":true""")]
   public async Task TryDeserializeDefinitionRejectsMalformedAndTypeMismatchedPayloadsSafely(string json)
   {
      var ok = FlagJsonCodec.TryDeserializeDefinition(Encoding.UTF8.GetBytes(json), out var def);

      await Assert.That(ok).IsFalse();
      await Assert.That(def).IsNull();
   }

   [Test]
   [Arguments("""{"globalKillSwitch":false,"flags":[{"key":123}]}""")]
   [Arguments("""{"globalKillSwitch":false,"flags":[{"key":"ok"},{"key":"bad","version":2.5}]}""")]
   [Arguments("""[]""")]
   [Arguments("""true""")]
   [Arguments("""{"globalKillSwitch":true,"flags":[{""")]
   public async Task TryDeserializeSnapshotDocumentRejectsInvalidPayloadsWithoutThrowing(string json)
   {
      var ok = FlagJsonCodec.TryDeserializeSnapshotDocument(Encoding.UTF8.GetBytes(json), out _, out var defs);

      await Assert.That(ok).IsFalse();
      await Assert.That(defs.Count).IsEqualTo(0);
   }

   [Test]
   [Arguments("Int32", "42", FlagValueKind.Int32, "42")]
   [Arguments("Int64", "9000000000", FlagValueKind.Int64, "9000000000")]
   [Arguments("Decimal", "19.95", FlagValueKind.Decimal, "19.95")]
   [Arguments("Decimal", "\"19.95\"", FlagValueKind.Decimal, "19.95")]
   [Arguments("Double", "3.5", FlagValueKind.Double, "3.5")]
   [Arguments("TimeSpan", "\"00:02:30\"", FlagValueKind.TimeSpan, "00:02:30")]
   [Arguments("TimeSpan", "50000000", FlagValueKind.TimeSpan, "00:00:05")]
   [Arguments("DateTimeOffset", "\"2027-01-02T03:04:05Z\"", FlagValueKind.DateTimeOffset, "2027-01-02T03:04:05.0000000+00:00")]
   [Arguments("Json", "\"{\\\"a\\\":1}\"", FlagValueKind.Json, "{\"a\":1}")]
   [Arguments("Boolean", "true", FlagValueKind.Boolean, "true")]
   [Arguments("Boolean", "false", FlagValueKind.Boolean, "false")]
   [Arguments("String", "\"hello\"", FlagValueKind.String, "hello")]
   public async Task ShorthandFallthroughOffAndKillSwitchValuesRespectValueKindRegardlessOfOrder(
      string valueKindName,
      string rawJsonLiteral,
      FlagValueKind expectedKind,
      string expectedInvariant)
   {
      var json = $$"""
         {
            "key": "reordered.flag",
            "killSwitchValue": {{rawJsonLiteral}},
            "offValue": {{rawJsonLiteral}},
            "fallthroughValue": {{rawJsonLiteral}},
            "fallthroughVariants": [
               { "variantKey": "v1", "value": {{rawJsonLiteral}}, "weightBasisPoints": 10000 }
            ],
            "rules": [
               { "id": "r1", "serveValue": {{rawJsonLiteral}}, "conditions": [] }
            ],
            "valueKind": "{{valueKindName}}",
            "enabled": true
         }
         """;

      var ok = FlagJsonCodec.TryDeserializeDefinition(Encoding.UTF8.GetBytes(json), out var def);

      await Assert.That(ok).IsTrue();
      await Assert.That(def).IsNotNull();
      await Assert.That(def!.ValueKind).IsEqualTo(expectedKind);
      await Assert.That(def.FallthroughValue.Kind).IsEqualTo(expectedKind);
      await Assert.That(def.OffValue.Kind).IsEqualTo(expectedKind);
      await Assert.That(def.KillSwitchValue.Kind).IsEqualTo(expectedKind);
      await Assert.That(def.FallthroughVariants![0].Value.Kind).IsEqualTo(expectedKind);
      await Assert.That(def.Rules[0].ServeValue.Kind).IsEqualTo(expectedKind);
      await Assert.That(def.FallthroughValue.ToInvariantString()).IsEqualTo(expectedInvariant);
   }

   [Test]
   [Arguments("""{"key":"f","enabled":true,"tags":{"enabled":false},"killSwitchActive":true}""")]
   [Arguments("""{"key":"f","enabled":true,"rules":{"enabled":false},"killSwitchActive":true}""")]
   [Arguments("""{"key":"f","enabled":true,"prerequisites":{"enabled":false},"killSwitchActive":true}""")]
   [Arguments("""{"key":"f","enabled":true,"fallthroughVariants":{"enabled":false},"killSwitchActive":true}""")]
   [Arguments("""{"key":"f","enabled":true,"schedule":["bad"],"killSwitchActive":true}""")]
   [Arguments("""{"key":"f","enabled":true,"fallthroughValue":{"k":"String","v":{"enabled":false}},"killSwitchActive":true}""")]
   [Arguments("""{"key":"f","enabled":true,"fallthroughValue":[1,2,3],"killSwitchActive":true}""")]
   [Arguments("""{"key":"f","enabled":true,"tags":["ok",{"enabled":false},[1,2]],"killSwitchActive":true}""")]
   public async Task MismatchedContainerShapesDoNotDesyncReaderOrCorruptSiblingFields(string json)
   {
      var ok = FlagJsonCodec.TryDeserializeDefinition(Encoding.UTF8.GetBytes(json), out var def);

      await Assert.That(ok).IsTrue();
      await Assert.That(def).IsNotNull();
      await Assert.That(def!.Key).IsEqualTo("f");
      await Assert.That(def.Enabled).IsTrue();
      await Assert.That(def.KillSwitchActive).IsTrue();
   }

   [Test]
   public async Task Int32WrapperRejectsOutOfRangeInt64WithoutSilentTruncation()
   {
      var overflowJson = Encoding.UTF8.GetBytes("""
         {
            "key": "overflow.int",
            "valueKind": "Int32",
            "enabled": true,
            "fallthroughValue": { "k": "Int32", "v": 9000000000 }
         }
         """);

      var ok = FlagJsonCodec.TryDeserializeDefinition(overflowJson, out var def);

      await Assert.That(ok).IsTrue();
      await Assert.That(def).IsNotNull();
      await Assert.That(def!.FallthroughValue.HasValue).IsFalse();
   }

   [Test]
   [Arguments(true)]
   [Arguments(false)]
   public async Task CodecRoundTripsUnicodeEscapesAllOperatorsAndOversizedSnapshots(bool indented)
   {
      var store = new InMemoryFlagStore();

      await store.SetAsync(new FlagDefinition
      {
         Key = "unicode.full",
         Namespace = "global",
         ValueKind = FlagValueKind.String,
         Enabled = true,
         KillSwitchActive = false,
         KillSwitchValue = "safe-\"quoted\"\nline2\t\\slash",
         OffValue = "off-🚀-日本語",
         FallthroughValue = new string('Ω', 2000),
         Description = "Line1\nLine2 \"quoted\"",
         Tags = ["tag-1", "🚀"],
         Rules =
         [
            new FlagRule
            {
               Id = "r-complex",
               Description = "desc",
               ServeValue = "matched",
               VariantKey = "v-match",
               BucketAttribute = "sessionId",
               Conditions =
               [
                  FlagCondition.Equal("region", "eu", caseSensitive: true),
                  FlagCondition.InSet("tenantId", ["a", "b"]),
                  FlagCondition.GreaterThanOrEqual("seats", "10"),
                  FlagCondition.SemVerAtLeast("version", "1.2.3-beta.4"),
                  FlagCondition.Exists("userId"),
                  FlagCondition.NotExists("blocked")
               ],
               RolloutVariants =
               [
                  new FlagVariantWeight { VariantKey = "c1", Value = "v1", WeightBasisPoints = 5000 },
                  new FlagVariantWeight { VariantKey = "c2", Value = "v2", WeightBasisPoints = 5000 }
               ]
            }
         ],
         Prerequisites =
         [
            new FlagPrerequisite { FlagKey = "root.flag", ExpectedValue = FlagValue.FromInt64(long.MinValue) }
         ],
         Schedule = new FlagScheduleWindow(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero))
      });

      var bytes = FlagJsonCodec.SerializeSnapshot(store.GetSnapshot(), indented);
      var ok = FlagJsonCodec.TryDeserializeSnapshotDocument(bytes, out var globalKill, out var defs);

      await Assert.That(ok).IsTrue();
      await Assert.That(globalKill).IsFalse();
      await Assert.That(defs.Count).IsEqualTo(1);

      var restored = defs[0];
      await Assert.That(restored.KillSwitchValue).IsEqualTo(FlagValue.FromString("safe-\"quoted\"\nline2\t\\slash"));
      await Assert.That(restored.OffValue).IsEqualTo(FlagValue.FromString("off-🚀-日本語"));
      await Assert.That(restored.FallthroughValue).IsEqualTo(FlagValue.FromString(new string('Ω', 2000)));
      await Assert.That(restored.Rules[0].Conditions.Count).IsEqualTo(6);
      await Assert.That(restored.Rules[0].RolloutVariants!.Count).IsEqualTo(2);
      await Assert.That(restored.Prerequisites[0].ExpectedValue).IsEqualTo(FlagValue.FromInt64(long.MinValue));
   }

   [Test]
   public async Task SerializeNullGuardsThrowArgumentNullException()
   {
      await Assert.That(() => FlagJsonCodec.SerializeDefinition(null!)).Throws<ArgumentNullException>();
      await Assert.That(() => FlagJsonCodec.SerializeSnapshot(null!)).Throws<ArgumentNullException>();
   }

   [Test]
   public async Task DecimalRoundTripPreservesFull28DigitPrecisionAcrossCompactAndIndentedJson()
   {
      var exact = decimal.Parse("12345678901234567890.12345678", NumberStyles.Number, CultureInfo.InvariantCulture);
      var def = FlagDefinition.CreateValue("exact.dec", FlagValue.FromDecimal(exact));

      var compact = FlagJsonCodec.SerializeDefinition(def, indented: false);
      var indented = FlagJsonCodec.SerializeDefinition(def, indented: true);

      await Assert.That(FlagJsonCodec.TryDeserializeDefinition(compact, out var cDef) && cDef!.FallthroughValue == FlagValue.FromDecimal(exact)).IsTrue();
      await Assert.That(FlagJsonCodec.TryDeserializeDefinition(indented, out var iDef) && iDef!.FallthroughValue == FlagValue.FromDecimal(exact)).IsTrue();
   }
}
