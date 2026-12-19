using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.FeatureFlags.Contracts.Enums;

/// <summary>
/// Built-in deterministic rollout bucketing hash algorithms.
/// </summary>
[FastEnum]
public enum FlagRolloutAlgorithm : byte
{
   /// <summary>FNV-1a 32-bit combined with Murmur3 fmix32 avalanche finalizer.</summary>
   MurmurFnv32 = 0,

   /// <summary>Pure 32-bit FNV-1a span hash.</summary>
   Fnv1a32 = 1
}
