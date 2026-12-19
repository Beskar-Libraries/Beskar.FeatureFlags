using System.Text;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.Memory.Owners;

namespace Beskar.FeatureFlags.Bucketing;

/// <summary>
/// Allocation-free pure 32-bit FNV-1a deterministic rollout bucketer.
/// </summary>
public sealed class Fnv1aFlagBucketer : IFlagBucketer
{
   private const uint FnvOffsetBasis = 2166136261u;
   private const uint FnvPrime = 16777619u;
   private const int StackByteThreshold = 256;

   /// <summary>Shared stateless instance.</summary>
   public static Fnv1aFlagBucketer Shared { get; } = new();

   /// <inheritdoc />
   public int ComputeBucket(
      ReadOnlySpan<char> flagKey,
      ReadOnlySpan<char> subjectKey,
      ReadOnlySpan<char> salt = default)
   {
      var hash = FnvOffsetBasis;

      hash = HashCharsUtf8(hash, salt.IsEmpty ? flagKey : salt);
      hash = unchecked((hash ^ (byte)':') * FnvPrime);
      hash = HashCharsUtf8(hash, subjectKey);

      return (int)(hash % 10_000u);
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

   private static uint HashBytes(uint hash, ReadOnlySpan<byte> bytes)
   {
      for (var i = 0; i < bytes.Length; i++)
      {
         hash = unchecked((hash ^ bytes[i]) * FnvPrime);
      }

      return hash;
   }
}
