using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Mqtt.Benchmarks;

internal sealed class BenchSignalObserver : IFlagChangeObserver
{
   private TaskCompletionSource? _tcs;

   public Task Arm()
   {
      var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      Volatile.Write(ref _tcs, tcs);
      return tcs.Task;
   }

   public ValueTask OnFlagChangedAsync(FlagChangeEvent change, CancellationToken ct = default)
   {
      Interlocked.Exchange(ref _tcs, null)?.TrySetResult();
      return ValueTask.CompletedTask;
   }
}
