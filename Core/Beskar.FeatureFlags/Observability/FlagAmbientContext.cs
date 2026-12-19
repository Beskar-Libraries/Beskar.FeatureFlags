using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Observability;

/// <summary>
/// Ambient asynchronous evaluation context stored via <see cref="AsyncLocal{T}"/> so request/tenant context flows automatically.
/// </summary>
public static class FlagAmbientContext
{
   private static readonly AsyncLocal<FlagContext?> CurrentHolder = new();

   /// <summary>Gets the ambient context for the current asynchronous flow, if any.</summary>
   public static FlagContext? Current => CurrentHolder.Value;

   /// <summary>Enters a scoped ambient context and returns a disposable handle that restores the prior context.</summary>
   public static FlagContextScope BeginScope(FlagContext context)
   {
      ArgumentNullException.ThrowIfNull(context);

      var previous = CurrentHolder.Value;
      CurrentHolder.Value = context;

      return new FlagContextScope(previous);
   }

   internal static void Restore(FlagContext? previous)
      => CurrentHolder.Value = previous;
}
