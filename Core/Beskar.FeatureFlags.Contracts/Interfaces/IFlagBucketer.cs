namespace Beskar.FeatureFlags.Contracts.Interfaces;

/// <summary>
/// Deterministic rollout bucketing algorithm mapping a flag key, salt, and subject key to basis points in <c>[0, 9999]</c>.
/// </summary>
public interface IFlagBucketer
{
   /// <summary>Computes a deterministic bucket in <c>[0, 9999]</c> (basis points, where 100 = 1%) without allocations.</summary>
   public int ComputeBucket(
      ReadOnlySpan<char> flagKey,
      ReadOnlySpan<char> subjectKey,
      ReadOnlySpan<char> salt = default);
}
