using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Tests.Fixtures;

public sealed class RecordingChangeObserver : IFlagChangeObserver
{
   private readonly Lock _lock = new();
   private readonly List<FlagChangeEvent> _events = [];

   public int Count
   {
      get
      {
         lock (_lock)
         {
            return _events.Count;
         }
      }
   }

   public IReadOnlyList<FlagChangeEvent> Snapshot()
   {
      lock (_lock)
      {
         return [.. _events];
      }
   }

   public ValueTask OnFlagChangedAsync(FlagChangeEvent change, CancellationToken ct = default)
   {
      lock (_lock)
      {
         _events.Add(change);
      }

      return ValueTask.CompletedTask;
   }
}
