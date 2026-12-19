using System.Runtime.InteropServices;

namespace Beskar.FeatureFlags.Contracts.Models;

[StructLayout(LayoutKind.Explicit)]
internal readonly struct FlagNumericUnion
{
   [FieldOffset(0)]
   public readonly long Int64;

   [FieldOffset(0)]
   public readonly double Double;

   [FieldOffset(0)]
   public readonly decimal Decimal;

   public FlagNumericUnion(long value)
   {
      Decimal = 0m;
      Double = 0d;
      Int64 = value;
   }

   public FlagNumericUnion(double value)
   {
      Decimal = 0m;
      Int64 = 0L;
      Double = value;
   }

   public FlagNumericUnion(decimal value)
   {
      Int64 = 0L;
      Double = 0d;
      Decimal = value;
   }
}
