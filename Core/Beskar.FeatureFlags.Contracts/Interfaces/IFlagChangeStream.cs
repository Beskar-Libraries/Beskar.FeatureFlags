using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Interfaces;

/// <summary>
/// Live asynchronous stream of flag change events for reactive services and real-time dashboards.
/// </summary>
public interface IFlagChangeStream
{
   /// <summary>Streams flag change events, optionally filtered to a specific flag key.</summary>
   public IAsyncEnumerable<FlagChangeEvent> WatchAsync(
      string? flagKeyFilter = null,
      CancellationToken ct = default);
}
