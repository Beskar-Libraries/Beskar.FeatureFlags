using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Tests.Fixtures;

internal sealed class ThrowingChangeObserver : IFlagChangeObserver
{
   public bool ShouldThrow { get; set; } = true;

   public ValueTask OnFlagChangedAsync(FlagChangeEvent change, CancellationToken ct = default)
   {
      if (ShouldThrow)
      {
         throw new InvalidOperationException("Simulated observer failure.");
      }

      return ValueTask.CompletedTask;
   }
}
