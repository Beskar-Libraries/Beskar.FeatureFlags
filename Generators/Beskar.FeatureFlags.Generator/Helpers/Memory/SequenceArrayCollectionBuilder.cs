using System.Runtime.CompilerServices;

namespace Beskar.FeatureFlags.Generator.Helpers.Memory;

internal static class SequenceArrayCollectionBuilder
{
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static SequenceArray<T> Create<T>(ReadOnlySpan<T> values)
      => new(values);
}
