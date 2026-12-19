namespace Beskar.FeatureFlags.EntityFrameworkCore.Entities;

/// <summary>
/// Singleton relational state row tracking the global emergency kill switch and monotonic store revision for lightweight change polling.
/// </summary>
public sealed class FlagSystemStateEntity
{
   /// <summary>Default primary key identifying the global state row.</summary>
   public const string DefaultRowId = "global";

   /// <summary>Primary row identifier.</summary>
   public required string Id { get; set; }

   /// <summary>Whether the global emergency kill switch is active across all flags.</summary>
   public bool GlobalKillSwitchActive { get; set; }

   /// <summary>Monotonically incremented revision number bumped on every flag or global state write.</summary>
   public long StateVersion { get; set; }

   /// <summary>UTC timestamp of the last state transition.</summary>
   public DateTimeOffset UpdatedAtUtc { get; set; }

   /// <summary>Optional actor who triggered the last state change.</summary>
   public string? UpdatedBy { get; set; }
}
