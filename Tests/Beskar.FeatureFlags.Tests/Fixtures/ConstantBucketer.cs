using Beskar.FeatureFlags.Contracts.Interfaces;

namespace Beskar.FeatureFlags.Tests.Fixtures;

public sealed class ConstantBucketer : IFlagBucketer
{
   public int BucketValue { get; set; } = 2500;

   public int ComputeBucket(ReadOnlySpan<char> flagKey, ReadOnlySpan<char> subjectKey, ReadOnlySpan<char> salt = default)
      => BucketValue;
}
