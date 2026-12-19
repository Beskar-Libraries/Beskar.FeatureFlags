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
   String = 5
}
