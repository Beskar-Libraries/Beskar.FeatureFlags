namespace Beskar.FeatureFlags.Generator.Models;

internal readonly record struct EnumMemberSpec(
   string Name,
   long SignedValue,
   ulong UnsignedValue,
   bool IsUnsigned);
