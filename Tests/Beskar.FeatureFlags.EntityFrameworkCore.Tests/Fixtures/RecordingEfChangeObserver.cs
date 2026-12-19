using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Tests.Fixtures;

internal sealed class RecordingEfChangeObserver : IFlagChangeObserver
{
   private readonly List<FlagChangeEvent> _events = [];

   public IReadOnlyList<FlagChangeEvent> Events => _events;

   public ValueTask OnFlagChangedAsync(FlagChangeEvent change, CancellationToken ct = default)
   {
      _events.Add(change);
      return ValueTask.CompletedTask;
   }
}
