using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Stores;

internal sealed class CompositeSnapshotCacheEntry(FlagSnapshot snapshot, long[] layerVersions)
{
   public FlagSnapshot Snapshot { get; } = snapshot;

   public long[] LayerVersions { get; } = layerVersions;
}
