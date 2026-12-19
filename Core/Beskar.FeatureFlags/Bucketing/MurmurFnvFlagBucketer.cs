using System.Runtime.CompilerServices;
using System.Text;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.Memory.Owners;

namespace Beskar.FeatureFlags.Bucketing;

/// <summary>
/// Allocation-free deterministic bucketer combining 32-bit FNV-1a UTF-8 span hashing with Murmur3 <c>fmix32</c> avalanche mixing.
/// </summary>
public sealed class MurmurFnvFlagBucketer : IFlagBucketer
{
   private const uint FnvOffsetBasis = 2166136261u;
   private const uint FnvPrime = 16777619u;
   private const int StackByteThreshold = 256;

   /// <summary>Shared stateless instance.</summary>
   public static MurmurFnvFlagBucketer Shared { get; } = new();

   /// <inheritdoc />
   public int ComputeBucket(
      ReadOnlySpan<char> flagKey,
      ReadOnlySpan<char> subjectKey,
      ReadOnlySpan<char> salt = default)
   {
      var hash = FnvOffsetBasis;

      hash = HashCharsUtf8(hash, salt.IsEmpty ? flagKey : salt);
      hash = HashByte(hash, (byte)':');
      hash = HashCharsUtf8(hash, subjectKey);

      hash = FinalizeMurmur32(hash);

      return (int)(hash % 10_000u);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private static uint HashByte(uint hash, byte value)
      => unchecked((hash ^ value) * FnvPrime);

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private static uint HashBytes(uint hash, ReadOnlySpan<byte> bytes)
   {
      for (var i = 0; i < bytes.Length; i++)
      {
         hash = unchecked((hash ^ bytes[i]) * FnvPrime);
      }

      return hash;
   }

   private static uint HashCharsUtf8(uint hash, ReadOnlySpan<char> chars)
   {
      if (chars.IsEmpty)
      {
         return hash;
      }

      var maxByteCount = Encoding.UTF8.GetMaxByteCount(chars.Length);

      if (maxByteCount <= StackByteThreshold)
      {
         Span<byte> stackBuffer = stackalloc byte[maxByteCount];
         var written = Encoding.UTF8.GetBytes(chars, stackBuffer);
         return HashBytes(hash, stackBuffer[..written]);
      }

      using var rented = new SpanOwner<byte>(maxByteCount, clearArray: false);
      var count = Encoding.UTF8.GetBytes(chars, rented.Span);
      return HashBytes(hash, rented.Span[..count]);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private static uint FinalizeMurmur32(uint h)
   {
      h ^= h >> 16;
      h = unchecked(h * 0x85ebca6bu);
      h ^= h >> 13;
      h = unchecked(h * 0xc2b2ae35u);
      h ^= h >> 16;
      return h;
   }
}
