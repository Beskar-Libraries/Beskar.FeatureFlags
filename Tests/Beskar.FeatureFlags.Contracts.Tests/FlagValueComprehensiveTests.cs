using System.Globalization;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Tests;

public sealed class FlagValueComprehensiveTests
{
   [Test]
   [Arguments(int.MinValue)]
   [Arguments(-1024)]
   [Arguments(-1)]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(42)]
   [Arguments(int.MaxValue)]
   public async Task Int32ValuesRoundTripAcrossCompatibleExtractorsAndRejectIncompatibleOnes(int raw)
   {
      var value = FlagValue.FromInt32(raw);
      FlagValue implicitValue = raw;

      await Assert.That(value.Kind).IsEqualTo(FlagValueKind.Int32);
      await Assert.That(value.HasValue).IsTrue();
      await Assert.That(value == implicitValue).IsTrue();
      await Assert.That(value.GetHashCode()).IsEqualTo(implicitValue.GetHashCode());

      await Assert.That(value.TryGetInt32(out var iv) && iv == raw).IsTrue();
      await Assert.That(value.TryGetInt64(out var lv) && lv == raw).IsTrue();
      await Assert.That(value.TryGetDouble(out var dv) && dv == raw).IsTrue();
      await Assert.That(value.TryGetDecimal(out var dec) && dec == raw).IsTrue();
      await Assert.That(value.ToInvariantString()).IsEqualTo(raw.ToString(CultureInfo.InvariantCulture));

      await Assert.That(value.TryGetBoolean(out _)).IsFalse();
      await Assert.That(value.TryGetString(out _)).IsFalse();
      await Assert.That(value.TryGetTimeSpan(out _)).IsFalse();
      await Assert.That(value.TryGetDateTimeOffset(out _)).IsFalse();
      await Assert.That(value.TryGetJson(out _)).IsFalse();
   }

   [Test]
   [Arguments(long.MinValue, false)]
   [Arguments(-2_147_483_649L, false)]
   [Arguments(-2_147_483_648L, true)]
   [Arguments(-1L, true)]
   [Arguments(0L, true)]
   [Arguments(2_147_483_647L, true)]
   [Arguments(2_147_483_648L, false)]
   [Arguments(long.MaxValue, false)]
   public async Task Int64ValuesRespectInt32RangeBoundsAndPreservePrecision(long raw, bool fitsInt32)
   {
      var value = FlagValue.FromInt64(raw);
      FlagValue implicitValue = raw;

      await Assert.That(value.Kind).IsEqualTo(FlagValueKind.Int64);
      await Assert.That(value == implicitValue).IsTrue();
      await Assert.That(value.TryGetInt64(out var lv) && lv == raw).IsTrue();
      await Assert.That(value.TryGetDecimal(out var dec) && dec == raw).IsTrue();
      await Assert.That(value.TryGetDouble(out var dv) && dv == (double)raw).IsTrue();
      await Assert.That(value.ToInvariantString()).IsEqualTo(raw.ToString(CultureInfo.InvariantCulture));

      var gotInt32 = value.TryGetInt32(out var iv);
      await Assert.That(gotInt32).IsEqualTo(fitsInt32);

      if (fitsInt32)
      {
         await Assert.That(iv).IsEqualTo((int)raw);
      }
   }

   [Test]
   [Arguments(0.0d)]
   [Arguments(-0.0d)]
   [Arguments(1.0d)]
   [Arguments(-1.5d)]
   [Arguments(double.Epsilon)]
   [Arguments(double.MinValue)]
   [Arguments(double.MaxValue)]
   [Arguments(double.PositiveInfinity)]
   [Arguments(double.NegativeInfinity)]
   [Arguments(double.NaN)]
   public async Task DoubleValuesPreserveBitwiseEqualityAndRejectNonDoubleExtractors(double raw)
   {
      var value = FlagValue.FromDouble(raw);
      FlagValue implicitValue = raw;

      await Assert.That(value.Kind).IsEqualTo(FlagValueKind.Double);
      await Assert.That(value.Equals(implicitValue)).IsTrue();
      await Assert.That(value.GetHashCode()).IsEqualTo(implicitValue.GetHashCode());
      await Assert.That(value.TryGetDouble(out var dv)).IsTrue();
      await Assert.That(BitConverter.DoubleToInt64Bits(dv)).IsEqualTo(BitConverter.DoubleToInt64Bits(raw));
      await Assert.That(value.ToInvariantString()).IsEqualTo(raw.ToString("R", CultureInfo.InvariantCulture));

      await Assert.That(value.TryGetBoolean(out _)).IsFalse();
      await Assert.That(value.TryGetInt32(out _)).IsFalse();
      await Assert.That(value.TryGetInt64(out _)).IsFalse();
      await Assert.That(value.TryGetDecimal(out _)).IsFalse();
      await Assert.That(value.TryGetString(out _)).IsFalse();
   }

   [Test]
   public async Task DoubleNegativeZeroAndPositiveZeroHaveDistinctBitwiseEquality()
   {
      var posZero = FlagValue.FromDouble(0.0d);
      var negZero = FlagValue.FromDouble(-0.0d);

      await Assert.That(posZero == negZero).IsFalse();
      await Assert.That(posZero != negZero).IsTrue();
   }

   [Test]
   [Arguments("0")]
   [Arguments("1.0")]
   [Arguments("1.00")]
   [Arguments("-0.0000001")]
   [Arguments("123456.789012345")]
   [Arguments("79228162514264337593543950335")]
   [Arguments("-79228162514264337593543950335")]
   public async Task DecimalValuesPreserveExactScaleAndHashConsistency(string decimalText)
   {
      var raw = decimal.Parse(decimalText, NumberStyles.Number, CultureInfo.InvariantCulture);
      var value = FlagValue.FromDecimal(raw);
      FlagValue implicitValue = raw;

      await Assert.That(value.Kind).IsEqualTo(FlagValueKind.Decimal);
      await Assert.That(value == implicitValue).IsTrue();
      await Assert.That(value.GetHashCode()).IsEqualTo(implicitValue.GetHashCode());
      await Assert.That(value.TryGetDecimal(out var dec) && dec == raw).IsTrue();
      await Assert.That(value.TryGetDouble(out var dv) && dv == (double)raw).IsTrue();
      await Assert.That(value.ToInvariantString()).IsEqualTo(raw.ToString(CultureInfo.InvariantCulture));
      await Assert.That(value.TryGetInt32(out _)).IsFalse();
      await Assert.That(value.TryGetInt64(out _)).IsFalse();
   }

   [Test]
   public async Task DecimalValuesWithEquivalentNumericValueAreEqualWithMatchingHashCodes()
   {
      var a = FlagValue.FromDecimal(1.5m);
      var b = FlagValue.FromDecimal(1.500m);

      await Assert.That(a == b).IsTrue();
      await Assert.That(a.GetHashCode()).IsEqualTo(b.GetHashCode());
   }

   [Test]
   [Arguments("0", true, "0")]
   [Arguments("42.75", true, "42.75")]
   [Arguments("-19.995", true, "-19.995")]
   [Arguments(" 123.45 ", true, "123.45")]
   [Arguments("1,250.50", true, "1250.50")]
   [Arguments("", false, "0")]
   [Arguments("abc", false, "0")]
   [Arguments("12.34.56", false, "0")]
   [Arguments("NaN", false, "0")]
   public async Task StringFlagValueParsesDecimalDeterministically(string input, bool expectedSuccess, string expectedDecimal)
   {
      var value = FlagValue.FromString(input);
      var parsed = value.TryGetDecimal(out var result);

      await Assert.That(parsed).IsEqualTo(expectedSuccess);

      if (expectedSuccess)
      {
         var expected = decimal.Parse(expectedDecimal, NumberStyles.Number, CultureInfo.InvariantCulture);
         await Assert.That(result).IsEqualTo(expected);
      }
   }

   [Test]
   [Arguments("00:00:00", true, 0L)]
   [Arguments("00:00:05", true, 50_000_000L)]
   [Arguments("01:30:00", true, 54_000_000_000L)]
   [Arguments("1.02:03:04", true, 937_840_000_000L)]
   [Arguments("-00:01:00", true, -600_000_000L)]
   [Arguments("not-a-duration", false, 0L)]
   [Arguments("", false, 0L)]
   public async Task StringFlagValueParsesTimeSpanDeterministically(string input, bool expectedSuccess, long expectedTicks)
   {
      var value = FlagValue.FromString(input);
      var parsed = value.TryGetTimeSpan(out var result);

      await Assert.That(parsed).IsEqualTo(expectedSuccess);

      if (expectedSuccess)
      {
         await Assert.That(result.Ticks).IsEqualTo(expectedTicks);
      }
   }

   [Test]
   [Arguments("2026-01-01T00:00:00Z", true, 2026, 1, 1, 0)]
   [Arguments("2027-06-15T14:30:00+02:00", true, 2027, 6, 15, 12)]
   [Arguments("2028-12-31T23:00:00-03:00", true, 2029, 1, 1, 2)]
   [Arguments("not-a-timestamp", false, 1, 1, 1, 0)]
   [Arguments("", false, 1, 1, 1, 0)]
   public async Task StringFlagValueParsesDateTimeOffsetDeterministically(
      string input,
      bool expectedSuccess,
      int expectedUtcYear,
      int expectedUtcMonth,
      int expectedUtcDay,
      int expectedUtcHour)
   {
      var value = FlagValue.FromString(input);
      var parsed = value.TryGetDateTimeOffset(out var result);

      await Assert.That(parsed).IsEqualTo(expectedSuccess);

      if (expectedSuccess)
      {
         var utc = result.ToUniversalTime();
         await Assert.That(utc.Year).IsEqualTo(expectedUtcYear);
         await Assert.That(utc.Month).IsEqualTo(expectedUtcMonth);
         await Assert.That(utc.Day).IsEqualTo(expectedUtcDay);
         await Assert.That(utc.Hour).IsEqualTo(expectedUtcHour);
      }
   }

   [Test]
   [Arguments(0L)]
   [Arguments(1L)]
   [Arguments(-1L)]
   [Arguments(10_000L)]
   [Arguments(864_000_000_000L)]
   [Arguments(long.MaxValue)]
   [Arguments(long.MinValue)]
   public async Task TimeSpanValuesRoundTripTicksAndFormatInvariantly(long ticks)
   {
      var ts = TimeSpan.FromTicks(ticks);
      var value = FlagValue.FromTimeSpan(ts);
      FlagValue implicitValue = ts;

      await Assert.That(value.Kind).IsEqualTo(FlagValueKind.TimeSpan);
      await Assert.That(value == implicitValue).IsTrue();
      await Assert.That(value.TryGetTimeSpan(out var extracted) && extracted == ts).IsTrue();
      await Assert.That(value.ToInvariantString()).IsEqualTo(ts.ToString("c", CultureInfo.InvariantCulture));
      await Assert.That(value.TryGetInt64(out _)).IsFalse();
   }

   [Test]
   [Arguments(2026, 5, 1, 10, 0, 0, 0)]
   [Arguments(2026, 5, 1, 12, 0, 0, 2)]
   [Arguments(2026, 5, 1, 5, 0, 0, -5)]
   [Arguments(1970, 1, 1, 0, 0, 0, 0)]
   [Arguments(2099, 12, 31, 23, 59, 59, 0)]
   public async Task DateTimeOffsetValuesNormalizeToUtcInstantAndPreserveEquality(
      int year,
      int month,
      int day,
      int hour,
      int minute,
      int second,
      int offsetHours)
   {
      var dto = new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.FromHours(offsetHours));
      var value = FlagValue.FromDateTimeOffset(dto);
      var utcEquivalent = FlagValue.FromDateTimeOffset(dto.ToUniversalTime());
      FlagValue implicitValue = dto;

      await Assert.That(value.Kind).IsEqualTo(FlagValueKind.DateTimeOffset);
      await Assert.That(value == utcEquivalent).IsTrue();
      await Assert.That(value == implicitValue).IsTrue();
      await Assert.That(value.GetHashCode()).IsEqualTo(utcEquivalent.GetHashCode());
      await Assert.That(value.TryGetDateTimeOffset(out var extracted)).IsTrue();
      await Assert.That(extracted.Offset).IsEqualTo(TimeSpan.Zero);
      await Assert.That(extracted.UtcTicks).IsEqualTo(dto.UtcTicks);
   }

   [Test]
   [Arguments("{\"Provider\":\"stripe\",\"MaxRetries\":3}", true, "stripe", 3)]
   [Arguments("{\"Provider\":\"adyen\",\"MaxRetries\":0}", true, "adyen", 0)]
   [Arguments("{}", true, null, 0)]
   [Arguments("null", false, null, 0)]
   [Arguments("{broken", false, null, 0)]
   [Arguments("[1,2,3]", false, null, 0)]
   public async Task JsonFlagValueDeserializesTypedPayloadsAndHandlesMalformedInput(
      string rawJson,
      bool expectedSuccess,
      string? expectedProvider,
      int expectedRetries)
   {
      var value = FlagValue.FromJson(rawJson);
      var ok = value.TryDeserializeJson(TestJsonPayloadContext.Default.TestJsonPayload, out var parsed);

      await Assert.That(ok).IsEqualTo(expectedSuccess);

      if (expectedSuccess)
      {
         await Assert.That(parsed).IsNotNull();
         await Assert.That(parsed!.Provider).IsEqualTo(expectedProvider);
         await Assert.That(parsed.MaxRetries).IsEqualTo(expectedRetries);
      }
   }

   [Test]
   [Arguments("")]
   [Arguments("   ")]
   [Arguments("\t\r\n")]
   public async Task FromJsonNormalizesWhitespaceToEmptyJsonObject(string blank)
   {
      var value = FlagValue.FromJson(blank);

      await Assert.That(value.Kind).IsEqualTo(FlagValueKind.Json);
      await Assert.That(value.TryGetJson(out var raw) && raw == "{}").IsTrue();
      await Assert.That(value.ToInvariantString()).IsEqualTo("{}");
   }

   [Test]
   public async Task JsonSerializationAndNullGuardsBehaveCorrectly()
   {
      var payload = new TestJsonPayload("paypal", 5);
      var serialized = FlagValue.FromJson(payload, TestJsonPayloadContext.Default.TestJsonPayload);

      await Assert.That(serialized.Kind).IsEqualTo(FlagValueKind.Json);
      await Assert.That(serialized.TryDeserializeJson(TestJsonPayloadContext.Default.TestJsonPayload, out var restored)).IsTrue();
      await Assert.That(restored).IsEqualTo(payload);

      await Assert.That(() => FlagValue.FromJson(payload, null!)).Throws<ArgumentNullException>();
      await Assert.That(() => serialized.TryDeserializeJson<TestJsonPayload>(null!, out _)).Throws<ArgumentNullException>();

      var whitespaceString = FlagValue.FromString("   ");
      await Assert.That(whitespaceString.TryGetJson(out _)).IsFalse();

      var jsonString = FlagValue.FromString("{\"Provider\":\"square\",\"MaxRetries\":2}");
      await Assert.That(jsonString.TryDeserializeJson(TestJsonPayloadContext.Default.TestJsonPayload, out var fromStr)).IsTrue();
      await Assert.That(fromStr).IsEqualTo(new TestJsonPayload("square", 2));
   }

   [Test]
   [Arguments(true, "true")]
   [Arguments(false, "false")]
   public async Task BooleanValuesRoundTripAndFormatLowercase(bool raw, string expectedText)
   {
      var value = FlagValue.FromBoolean(raw);
      FlagValue implicitValue = raw;

      await Assert.That(value.Kind).IsEqualTo(FlagValueKind.Boolean);
      await Assert.That(value == implicitValue).IsTrue();
      await Assert.That(value.TryGetBoolean(out var extracted) && extracted == raw).IsTrue();
      await Assert.That(value.ToInvariantString()).IsEqualTo(expectedText);
   }

   [Test]
   public async Task FromStringCoercesNullToEmptyString()
   {
      var value = FlagValue.FromString(null!);

      await Assert.That(value.Kind).IsEqualTo(FlagValueKind.String);
      await Assert.That(value.TryGetString(out var s) && s.Length == 0).IsTrue();
      await Assert.That(value.ToInvariantString()).IsEqualTo(string.Empty);
   }
}
