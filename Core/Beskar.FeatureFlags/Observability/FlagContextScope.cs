using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Observability;

/// <summary>
/// Disposable scope restoring the previous ambient <see cref="FlagContext"/> when exited.
/// </summary>
public readonly struct FlagContextScope : IDisposable
{
   private readonly FlagContext? _previous;

   internal FlagContextScope(FlagContext? previous)
   {
      _previous = previous;
   }

   /// <inheritdoc />
   public void Dispose()
      => FlagAmbientContext.Restore(_previous);
}
