using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.FeatureFlags.Contracts.Enums;

/// <summary>
/// Runtime value kind carried by a feature flag or live configuration entry.
/// </summary>
[FastEnum]
public enum FlagValueKind : byte
{
   /// <summary>Unset or empty flag value.</summary>
   None = 0,

   /// <summary>Boolean true/false toggle value.</summary>
   Boolean = 1,

   /// <summary>32-bit signed integer value.</summary>
   Int32 = 2,

   /// <summary>64-bit signed integer value.</summary>
   Int64 = 3,

   /// <summary>Double-precision floating-point value.</summary>
   Double = 4,

   /// <summary>UTF-16 string value.</summary>
   String = 5,

   /// <summary>Exact base-10 decimal value suited for financial, pricing, and threshold configuration.</summary>
   Decimal = 6,

   /// <summary>Duration value suited for timeouts, TTLs, retry delays, and rate-limit windows.</summary>
   TimeSpan = 7,

   /// <summary>UTC timestamp value suited for cutover dates, schedules, and maintenance deadlines.</summary>
   DateTimeOffset = 8,

   /// <summary>Raw JSON payload suited for structured configuration objects and lists.</summary>
   Json = 9
}
