using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Tests;

public sealed class FlagValueTests
{
   [Test]
   public async Task AllTenKindsRoundTripWithoutBoxingAndFormatInvariantly()
   {
      FlagValue noneVal = FlagValue.None;
      FlagValue boolVal = true;
      FlagValue intVal = 42;
      FlagValue longVal = 9_000_000_000L;
      FlagValue doubleVal = 3.25d;
      FlagValue decVal = 19.95m;
      FlagValue strVal = "hello";
      var duration = TimeSpan.FromSeconds(45);
      FlagValue tsVal = duration;
      var stamp = new DateTimeOffset(2026, 12, 19, 10, 30, 0, TimeSpan.Zero);
      FlagValue dtoVal = stamp;
      var jsonVal = FlagValue.FromJson(new TestJsonPayload("stripe", 3), TestJsonPayloadContext.Default.TestJsonPayload);

      await Assert.That(noneVal.HasValue).IsFalse();
      await Assert.That(noneVal.Kind).IsEqualTo(FlagValueKind.None);

      await Assert.That(boolVal.TryGetBoolean(out var b) && b).IsTrue();
      await Assert.That(boolVal.ToInvariantString()).IsEqualTo("true");

      await Assert.That(intVal.TryGetInt32(out var iv) && iv == 42).IsTrue();
      await Assert.That(intVal.TryGetInt64(out var ivAsLong) && ivAsLong == 42L).IsTrue();
      await Assert.That(intVal.TryGetDecimal(out var ivAsDec) && ivAsDec == 42m).IsTrue();
      await Assert.That(intVal.TryGetDouble(out var ivAsDbl) && ivAsDbl == 42d).IsTrue();

      await Assert.That(longVal.TryGetInt64(out var lv) && lv == 9_000_000_000L).IsTrue();
      await Assert.That(longVal.TryGetInt32(out _)).IsFalse();

      await Assert.That(doubleVal.TryGetDouble(out var dv) && dv == 3.25d).IsTrue();
      await Assert.That(doubleVal.ToInvariantString()).IsEqualTo("3.25");

      await Assert.That(decVal.TryGetDecimal(out var mv) && mv == 19.95m).IsTrue();
      await Assert.That(decVal.ToInvariantString()).IsEqualTo("19.95");

      await Assert.That(strVal.TryGetString(out var sv) && sv == "hello").IsTrue();

      await Assert.That(tsVal.TryGetTimeSpan(out var tsv) && tsv == duration).IsTrue();
      await Assert.That(tsVal.ToInvariantString()).IsEqualTo("00:00:45");

      await Assert.That(dtoVal.TryGetDateTimeOffset(out var dtov) && dtov == stamp).IsTrue();
      await Assert.That(dtoVal.ToInvariantString()).IsEqualTo("2026-12-19T10:30:00.0000000+00:00");

      await Assert.That(jsonVal.Kind).IsEqualTo(FlagValueKind.Json);
      await Assert.That(jsonVal.TryDeserializeJson(TestJsonPayloadContext.Default.TestJsonPayload, out var deserialized)).IsTrue();
      await Assert.That(deserialized).IsEqualTo(new TestJsonPayload("stripe", 3));
   }

   [Test]
   public async Task StringCoercionAndEqualityHandleEdgeCases()
   {
      var decStr = FlagValue.FromString("12.345");
      var tsStr = FlagValue.FromString("00:02:30");
      var dtoStr = FlagValue.FromString("2026-07-01T08:00:00Z");
      var invalidJson = FlagValue.FromJson("{not-valid-json");

      await Assert.That(decStr.TryGetDecimal(out var dec) && dec == 12.345m).IsTrue();
      await Assert.That(tsStr.TryGetTimeSpan(out var ts) && ts == TimeSpan.FromSeconds(150)).IsTrue();
      await Assert.That(dtoStr.TryGetDateTimeOffset(out var dto) && dto.Year == 2026 && dto.Month == 7).IsTrue();
      await Assert.That(invalidJson.TryDeserializeJson(TestJsonPayloadContext.Default.TestJsonPayload, out _)).IsFalse();

      var decA = FlagValue.FromDecimal(1.50m);
      var decB = FlagValue.FromDecimal(1.5m);
      var intOne = FlagValue.FromInt32(1);
      var longOne = FlagValue.FromInt64(1L);

      await Assert.That(decA == decB).IsTrue();
      await Assert.That(decA.GetHashCode()).IsEqualTo(decB.GetHashCode());
      await Assert.That(intOne != longOne).IsTrue();
      await Assert.That(FlagValue.FromJson("   ").ToInvariantString()).IsEqualTo("{}");
   }
}
