namespace Beskar.FeatureFlags.Generator.Tests.Fixtures;

public enum UnsignedFlagEnum : ulong
{
   None = 0UL,
   HighBit = 1UL << 63,
   All = ulong.MaxValue
}
