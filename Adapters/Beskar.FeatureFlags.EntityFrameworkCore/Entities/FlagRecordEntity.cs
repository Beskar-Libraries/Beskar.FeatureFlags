namespace Beskar.FeatureFlags.EntityFrameworkCore.Entities;

/// <summary>
/// Relational entity persisting a versioned feature flag or live configuration definition.
/// </summary>
public sealed class FlagRecordEntity
{
   /// <summary>Primary flag key (for example, <c>commerce.express-checkout</c>).</summary>
   public required string Key { get; set; }

   /// <summary>Logical flag namespace.</summary>
   public required string Namespace { get; set; }

   /// <summary>Stored value kind name (for example, <c>Boolean</c>, <c>Int32</c>, or <c>String</c>).</summary>
   public required string ValueKind { get; set; }

   /// <summary>Whether the flag is currently enabled.</summary>
   public bool Enabled { get; set; }

   /// <summary>Whether the per-flag emergency kill switch is active.</summary>
   public bool KillSwitchActive { get; set; }

   /// <summary>Invariant string representation of the active fallthrough value for direct SQL inspection.</summary>
   public required string FallthroughValueText { get; set; }

   /// <summary>Complete UTF-8 JSON definition preserving targeting rules, variants, schedules, prerequisites, and tags.</summary>
   public required string DefinitionJson { get; set; }

   /// <summary>Optional human-readable description.</summary>
   public string? Description { get; set; }

   /// <summary>Monotonically increasing version number acting as optimistic concurrency token.</summary>
   public long Version { get; set; }

   /// <summary>UTC timestamp of the last update.</summary>
   public DateTimeOffset UpdatedAtUtc { get; set; }

   /// <summary>Optional actor who last updated this flag.</summary>
   public string? UpdatedBy { get; set; }
}
