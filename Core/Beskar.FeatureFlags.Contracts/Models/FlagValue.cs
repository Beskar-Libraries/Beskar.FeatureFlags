using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Beskar.FeatureFlags.Contracts.Enums;

namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Allocation-free tagged union holding a typed feature flag or live configuration value without boxing primitives.
/// </summary>
public readonly struct FlagValue : IEquatable<FlagValue>
{
   private readonly FlagNumericUnion _numeric;
   private readonly string? _stringValue;

   private FlagValue(FlagValueKind kind, FlagNumericUnion numeric, string? stringValue)
   {
      Kind = kind;
      _numeric = numeric;
      _stringValue = stringValue;
   }

   /// <summary>Empty unset flag value.</summary>
   public static FlagValue None => default;

   /// <summary>Boolean <c>true</c> flag value.</summary>
   public static FlagValue True => new(FlagValueKind.Boolean, new FlagNumericUnion(1L), null);

   /// <summary>Boolean <c>false</c> flag value.</summary>
   public static FlagValue False => new(FlagValueKind.Boolean, new FlagNumericUnion(0L), null);

   /// <summary>Stored value kind.</summary>
   public FlagValueKind Kind { get; }

   /// <summary>Whether this instance carries a value.</summary>
   public bool HasValue => Kind != FlagValueKind.None;

   /// <summary>Creates a boolean flag value.</summary>
   public static FlagValue FromBoolean(bool value)
      => value ? True : False;

   /// <summary>Creates a 32-bit integer flag value.</summary>
   public static FlagValue FromInt32(int value)
      => new(FlagValueKind.Int32, new FlagNumericUnion(value), null);

   /// <summary>Creates a 64-bit integer flag value.</summary>
   public static FlagValue FromInt64(long value)
      => new(FlagValueKind.Int64, new FlagNumericUnion(value), null);

   /// <summary>Creates a double-precision floating-point flag value.</summary>
   public static FlagValue FromDouble(double value)
      => new(FlagValueKind.Double, new FlagNumericUnion(value), null);

   /// <summary>Creates an exact decimal flag value.</summary>
   public static FlagValue FromDecimal(decimal value)
      => new(FlagValueKind.Decimal, new FlagNumericUnion(value), null);

   /// <summary>Creates a string flag value.</summary>
   public static FlagValue FromString(string value)
      => new(FlagValueKind.String, default, value ?? string.Empty);

   /// <summary>Creates a duration flag value stored compactly as ticks.</summary>
   public static FlagValue FromTimeSpan(TimeSpan value)
      => new(FlagValueKind.TimeSpan, new FlagNumericUnion(value.Ticks), null);

   /// <summary>Creates a UTC timestamp flag value stored compactly as UTC ticks.</summary>
   public static FlagValue FromDateTimeOffset(DateTimeOffset value)
      => new(FlagValueKind.DateTimeOffset, new FlagNumericUnion(value.UtcTicks), null);

   /// <summary>Creates a structured JSON flag value from raw JSON text.</summary>
   public static FlagValue FromJson(string rawJson)
      => new(FlagValueKind.Json, default, string.IsNullOrWhiteSpace(rawJson) ? "{}" : rawJson);

   /// <summary>Serializes a strongly-typed object into a structured JSON flag value using NativeAOT-safe <see cref="JsonTypeInfo{T}"/>.</summary>
   public static FlagValue FromJson<T>(T value, JsonTypeInfo<T> jsonTypeInfo)
   {
      ArgumentNullException.ThrowIfNull(jsonTypeInfo);
      return FromJson(JsonSerializer.Serialize(value, jsonTypeInfo));
   }

   /// <summary>Implicitly converts a boolean to a <see cref="FlagValue"/>.</summary>
   public static implicit operator FlagValue(bool value) => FromBoolean(value);

   /// <summary>Implicitly converts a 32-bit integer to a <see cref="FlagValue"/>.</summary>
   public static implicit operator FlagValue(int value) => FromInt32(value);

   /// <summary>Implicitly converts a 64-bit integer to a <see cref="FlagValue"/>.</summary>
   public static implicit operator FlagValue(long value) => FromInt64(value);

   /// <summary>Implicitly converts a double to a <see cref="FlagValue"/>.</summary>
   public static implicit operator FlagValue(double value) => FromDouble(value);

   /// <summary>Implicitly converts a decimal to a <see cref="FlagValue"/>.</summary>
   public static implicit operator FlagValue(decimal value) => FromDecimal(value);

   /// <summary>Implicitly converts a string to a <see cref="FlagValue"/>.</summary>
   public static implicit operator FlagValue(string value) => FromString(value);

   /// <summary>Implicitly converts a <see cref="TimeSpan"/> to a <see cref="FlagValue"/>.</summary>
   public static implicit operator FlagValue(TimeSpan value) => FromTimeSpan(value);

   /// <summary>Implicitly converts a <see cref="DateTimeOffset"/> to a <see cref="FlagValue"/>.</summary>
   public static implicit operator FlagValue(DateTimeOffset value) => FromDateTimeOffset(value);

   /// <summary>Attempts to extract a boolean value.</summary>
   public bool TryGetBoolean(out bool value)
   {
      if (Kind == FlagValueKind.Boolean)
      {
         value = _numeric.Int64 != 0;
         return true;
      }

      value = false;
      return false;
   }

   /// <summary>Attempts to extract a 32-bit integer value.</summary>
   public bool TryGetInt32(out int value)
   {
      if (Kind == FlagValueKind.Int32)
      {
         value = unchecked((int)_numeric.Int64);
         return true;
      }

      if (Kind == FlagValueKind.Int64 && _numeric.Int64 >= int.MinValue && _numeric.Int64 <= int.MaxValue)
      {
         value = (int)_numeric.Int64;
         return true;
      }

      value = 0;
      return false;
   }

   /// <summary>Attempts to extract a 64-bit integer value.</summary>
   public bool TryGetInt64(out long value)
   {
      if (Kind is FlagValueKind.Int64 or FlagValueKind.Int32)
      {
         value = _numeric.Int64;
         return true;
      }

      value = 0;
      return false;
   }

   /// <summary>Attempts to extract a double-precision floating-point value.</summary>
   public bool TryGetDouble(out double value)
   {
      if (Kind == FlagValueKind.Double)
      {
         value = _numeric.Double;
         return true;
      }

      if (Kind is FlagValueKind.Int32 or FlagValueKind.Int64)
      {
         value = _numeric.Int64;
         return true;
      }

      if (Kind == FlagValueKind.Decimal)
      {
         value = (double)_numeric.Decimal;
         return true;
      }

      value = 0;
      return false;
   }

   /// <summary>Attempts to extract an exact decimal value.</summary>
   public bool TryGetDecimal(out decimal value)
   {
      if (Kind == FlagValueKind.Decimal)
      {
         value = _numeric.Decimal;
         return true;
      }

      if (Kind is FlagValueKind.Int32 or FlagValueKind.Int64)
      {
         value = _numeric.Int64;
         return true;
      }

      if (Kind == FlagValueKind.String
         && decimal.TryParse(_stringValue, NumberStyles.Number, CultureInfo.InvariantCulture, out value))
      {
         return true;
      }

      value = 0m;
      return false;
   }

   /// <summary>Attempts to extract a string value.</summary>
   public bool TryGetString(out string value)
   {
      if (Kind == FlagValueKind.String)
      {
         value = _stringValue ?? string.Empty;
         return true;
      }

      value = string.Empty;
      return false;
   }

   /// <summary>Attempts to extract a <see cref="TimeSpan"/> duration value.</summary>
   public bool TryGetTimeSpan(out TimeSpan value)
   {
      if (Kind == FlagValueKind.TimeSpan)
      {
         value = TimeSpan.FromTicks(_numeric.Int64);
         return true;
      }

      if (Kind == FlagValueKind.String
         && TimeSpan.TryParse(_stringValue, CultureInfo.InvariantCulture, out value))
      {
         return true;
      }

      value = default;
      return false;
   }

   /// <summary>Attempts to extract a UTC <see cref="DateTimeOffset"/> value.</summary>
   public bool TryGetDateTimeOffset(out DateTimeOffset value)
   {
      if (Kind == FlagValueKind.DateTimeOffset)
      {
         value = new DateTimeOffset(_numeric.Int64, TimeSpan.Zero);
         return true;
      }

      if (Kind == FlagValueKind.String
         && DateTimeOffset.TryParse(_stringValue, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out value))
      {
         return true;
      }

      value = default;
      return false;
   }

   /// <summary>Attempts to extract raw JSON text.</summary>
   public bool TryGetJson(out string rawJson)
   {
      if (Kind is FlagValueKind.Json or FlagValueKind.String && !string.IsNullOrWhiteSpace(_stringValue))
      {
         rawJson = _stringValue;
         return true;
      }

      rawJson = string.Empty;
      return false;
   }

   /// <summary>Attempts to deserialize a structured JSON value without reflection using <paramref name="jsonTypeInfo"/>.</summary>
   public bool TryDeserializeJson<T>(JsonTypeInfo<T> jsonTypeInfo, out T? value)
   {
      ArgumentNullException.ThrowIfNull(jsonTypeInfo);

      if (!TryGetJson(out var rawJson))
      {
         value = default;
         return false;
      }

      try
      {
         value = JsonSerializer.Deserialize(rawJson, jsonTypeInfo);
         return value is not null;
      }
      catch (JsonException)
      {
         value = default;
         return false;
      }
   }

   /// <summary>Formats the stored value into an invariant string representation.</summary>
   public string ToInvariantString()
      => Kind switch
      {
         FlagValueKind.Boolean => _numeric.Int64 != 0 ? "true" : "false",
         FlagValueKind.Int32 => ((int)_numeric.Int64).ToString(CultureInfo.InvariantCulture),
         FlagValueKind.Int64 => _numeric.Int64.ToString(CultureInfo.InvariantCulture),
         FlagValueKind.Double => _numeric.Double.ToString("R", CultureInfo.InvariantCulture),
         FlagValueKind.Decimal => _numeric.Decimal.ToString(CultureInfo.InvariantCulture),
         FlagValueKind.String => _stringValue ?? string.Empty,
         FlagValueKind.TimeSpan => TimeSpan.FromTicks(_numeric.Int64).ToString("c", CultureInfo.InvariantCulture),
         FlagValueKind.DateTimeOffset => new DateTimeOffset(_numeric.Int64, TimeSpan.Zero).ToString("O", CultureInfo.InvariantCulture),
         FlagValueKind.Json => _stringValue ?? "{}",
         _ => string.Empty
      };

   /// <inheritdoc />
   public bool Equals(FlagValue other)
   {
      if (Kind != other.Kind)
      {
         return false;
      }

      return Kind switch
      {
         FlagValueKind.None => true,
         FlagValueKind.Boolean or FlagValueKind.Int32 or FlagValueKind.Int64 or FlagValueKind.TimeSpan or FlagValueKind.DateTimeOffset => _numeric.Int64 == other._numeric.Int64,
         FlagValueKind.Double => BitConverter.DoubleToInt64Bits(_numeric.Double) == BitConverter.DoubleToInt64Bits(other._numeric.Double),
         FlagValueKind.Decimal => _numeric.Decimal == other._numeric.Decimal,
         FlagValueKind.String or FlagValueKind.Json => string.Equals(_stringValue, other._stringValue, StringComparison.Ordinal),
         _ => false
      };
   }

   /// <inheritdoc />
   public override bool Equals(object? obj)
      => obj is FlagValue other && Equals(other);

   /// <inheritdoc />
   public override int GetHashCode()
      => Kind switch
      {
         FlagValueKind.None => 0,
         FlagValueKind.Boolean or FlagValueKind.Int32 or FlagValueKind.Int64 or FlagValueKind.TimeSpan or FlagValueKind.DateTimeOffset => HashCode.Combine(Kind, _numeric.Int64),
         FlagValueKind.Double => HashCode.Combine(Kind, BitConverter.DoubleToInt64Bits(_numeric.Double)),
         FlagValueKind.Decimal => HashCode.Combine(Kind, _numeric.Decimal),
         FlagValueKind.String or FlagValueKind.Json => HashCode.Combine(Kind, _stringValue),
         _ => 0
      };

   /// <inheritdoc />
   public override string ToString()
      => ToInvariantString();

   /// <summary>Compares two <see cref="FlagValue"/> instances for equality.</summary>
   public static bool operator ==(FlagValue left, FlagValue right) => left.Equals(right);

   /// <summary>Compares two <see cref="FlagValue"/> instances for inequality.</summary>
   public static bool operator !=(FlagValue left, FlagValue right) => !left.Equals(right);
}
