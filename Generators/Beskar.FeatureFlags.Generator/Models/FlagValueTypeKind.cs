namespace Beskar.FeatureFlags.Generator.Models;

internal enum FlagValueTypeKind : byte
{
   Boolean = 0,
   Int32 = 1,
   Int64 = 2,
   Double = 3,
   Decimal = 4,
   String = 5,
   TimeSpan = 6,
   DateTimeOffset = 7,
   Json = 8,
   Enum = 9
}
