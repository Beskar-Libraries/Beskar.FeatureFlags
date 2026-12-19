namespace Beskar.FeatureFlags.EntityFrameworkCore.Options;

/// <summary>
/// Configuration options for <c>Beskar.FeatureFlags.EntityFrameworkCore</c> table mapping, startup hydration, and optional database polling.
/// </summary>
public sealed class FlagEfCoreOptions
{
   /// <summary>Optional database schema (for example, <c>flags</c> or <c>dbo</c>).</summary>
   public string? Schema { get; set; }

   /// <summary>Table name storing flag definitions (defaults to <c>beskar_flags</c>).</summary>
   public string FlagsTableName { get; set; } = "beskar_flags";

   /// <summary>Table name storing global kill switch and revision metadata (defaults to <c>beskar_flag_state</c>).</summary>
   public string StateTableName { get; set; } = "beskar_flag_state";

   /// <summary>Optional background refresh interval polling <c>StateVersion</c> for external database edits when MQTT sync is not used.</summary>
   public TimeSpan? PollInterval { get; set; }

   /// <summary>Whether writes received over remote MQTT sync should also be persisted to the local database (defaults to <c>false</c> to avoid duplicate cluster DB writes).</summary>
   public bool PersistRemoteMqttUpdates { get; set; }
}
