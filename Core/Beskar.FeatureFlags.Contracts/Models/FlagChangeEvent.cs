using Beskar.FeatureFlags.Contracts.Enums;

namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Immutable event emitted whenever a flag definition or kill switch state changes.
/// </summary>
public sealed class FlagChangeEvent
{
   /// <summary>Key of the affected flag, or <c>"*"</c> for global kill-switch and full reload events.</summary>
   public required string FlagKey { get; init; }

   /// <summary>Logical namespace of the affected flag.</summary>
   public string Namespace { get; init; } = "default";

   /// <summary>Type of change applied.</summary>
   public required FlagChangeKind Kind { get; init; }

   /// <summary>Snapshot or flag version after the change.</summary>
   public long Version { get; init; }

   /// <summary>Optional actor who initiated the change.</summary>
   public string? Actor { get; init; }

   /// <summary>Optional human-readable reason for the change.</summary>
   public string? Reason { get; init; }

   /// <summary>Origin source (for example, <c>local</c>, <c>file</c>, or <c>mqtt:node-2</c>).</summary>
   public string? Source { get; init; }

   /// <summary>Optional correlation identifier linking related changes.</summary>
   public string? CorrelationId { get; init; }

   /// <summary>UTC timestamp at which the change occurred.</summary>
   public required DateTimeOffset OccurredAtUtc { get; init; }

   /// <summary>Flag definition prior to the change, when applicable.</summary>
   public FlagDefinition? Previous { get; init; }

   /// <summary>Flag definition after the change, when applicable.</summary>
   public FlagDefinition? Current { get; init; }

   /// <summary>Current state of the global emergency kill switch after this change.</summary>
   public bool GlobalKillSwitchActive { get; init; }
}
