using Beskar.Audit.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Audit.Options;

/// <summary>
/// Configuration options controlling how <c>Beskar.FeatureFlags</c> mutations are recorded in <c>Beskar.Audit</c>.
/// </summary>
public sealed class FlagAuditOptions
{
   /// <summary>Audit event category (defaults to <c>FeatureFlags</c>).</summary>
   public string Category { get; set; } = "FeatureFlags";

   /// <summary>Audit scope type partitioned by flag namespace (defaults to <c>flags</c>).</summary>
   public string ScopeType { get; set; } = "flags";

   /// <summary>Severity recorded for routine flag creations, updates, and rollouts.</summary>
   public AuditSeverity DefaultSeverity { get; set; } = AuditSeverity.Notice;

   /// <summary>Severity recorded when a per-flag or global emergency kill switch is toggled.</summary>
   public AuditSeverity KillSwitchSeverity { get; set; } = AuditSeverity.Critical;

   /// <summary>Whether to also audit changes received from remote cluster nodes (defaults to <c>false</c> to avoid duplicate cluster audit entries).</summary>
   public bool AuditRemoteClusterChanges { get; set; }

   /// <summary>Whether to audit internal cache-refresh reloads such as EF Core startup/poll syncs (defaults to <c>false</c>).</summary>
   public bool AuditInternalRefreshes { get; set; }

   /// <summary>
   /// Optional delegate producing a custom human-readable audit message for a <see cref="FlagChangeEvent"/>.
   /// When <c>null</c> or returning <c>null</c>, the built-in default message is used.
   /// </summary>
   public Func<FlagChangeEvent, string?>? MessageFormatter { get; set; }
}
