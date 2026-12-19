namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Optional UTC time window during which a feature flag is active.
/// </summary>
public readonly record struct FlagScheduleWindow(
   DateTimeOffset? StartsAtUtc,
   DateTimeOffset? EndsAtUtc)
{
   /// <summary>Returns whether <paramref name="utcNow"/> falls inside the configured inclusive start and exclusive end bounds.</summary>
   public bool IsActiveAt(DateTimeOffset utcNow)
   {
      if (StartsAtUtc.HasValue && utcNow < StartsAtUtc.Value)
      {
         return false;
      }

      if (EndsAtUtc.HasValue && utcNow >= EndsAtUtc.Value)
      {
         return false;
      }

      return true;
   }
}
