using System.Globalization;
using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.Contracts.Primitives;
using Beskar.FeatureFlags.Audit.Options;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Audit.Observers;

/// <summary>
/// Automatic <see cref="IFlagChangeObserver"/> recording every feature flag mutation, rollout change, and kill-switch toggle to <see cref="IAuditRecorder"/>.
/// </summary>
public sealed class AuditingFlagChangeObserver : IFlagChangeObserver
{
   private readonly IAuditRecorder _auditRecorder;
   private readonly FlagAuditOptions _options;

   /// <summary>Initializes a new <see cref="AuditingFlagChangeObserver"/>.</summary>
   public AuditingFlagChangeObserver(IAuditRecorder auditRecorder, FlagAuditOptions? options = null)
   {
      ArgumentNullException.ThrowIfNull(auditRecorder);

      _auditRecorder = auditRecorder;
      _options = options ?? new FlagAuditOptions();
   }

   /// <inheritdoc />
   public async ValueTask OnFlagChangedAsync(FlagChangeEvent change, CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(change);

      if (!_options.AuditRemoteClusterChanges
         && change.Source is not null
         && change.Source.StartsWith("mqtt:", StringComparison.Ordinal))
      {
         return;
      }

      if (!_options.AuditInternalRefreshes
         && string.Equals(change.Source, "efcore:refresh", StringComparison.Ordinal))
      {
         return;
      }

      var (eventCode, severity, defaultMessage) = ClassifyChange(change);
      var message = _options.MessageFormatter?.Invoke(change) ?? defaultMessage;

      await _auditRecorder.RecordRawAsync(
         eventCode: eventCode,
         scopeType: _options.ScopeType,
         scopeId: change.Namespace,
         actorId: change.Actor ?? "system",
         targetId: change.FlagKey,
         fields: (ref AuditExtraFieldsWriter fields) => WriteFields(ref fields, change),
         message: message,
         severity: severity,
         category: _options.Category,
         ct: ct).ConfigureAwait(false);
   }

   private (string EventCode, AuditSeverity Severity, string Message) ClassifyChange(FlagChangeEvent change)
      => change.Kind switch
      {
         FlagChangeKind.Created => (
            "flag.created",
            _options.DefaultSeverity,
            string.Create(CultureInfo.InvariantCulture, $"Created flag '{change.FlagKey}' (v{change.Version}).")),

         FlagChangeKind.Updated => (
            "flag.updated",
            _options.DefaultSeverity,
            string.Create(CultureInfo.InvariantCulture, $"Updated flag '{change.FlagKey}' (v{change.Version}).")),

         FlagChangeKind.Deleted => (
            "flag.deleted",
            AuditSeverity.Warning,
            string.Create(CultureInfo.InvariantCulture, $"Deleted flag '{change.FlagKey}'.")),

         FlagChangeKind.KillSwitchToggled => change.Current?.KillSwitchActive == true
            ? (
               "flag.kill_switch.activated",
               _options.KillSwitchSeverity,
               string.Create(CultureInfo.InvariantCulture, $"ACTIVATED emergency kill switch on flag '{change.FlagKey}'."))
            : (
               "flag.kill_switch.deactivated",
               AuditSeverity.Warning,
               string.Create(CultureInfo.InvariantCulture, $"Cleared emergency kill switch on flag '{change.FlagKey}'.")),

         FlagChangeKind.GlobalKillSwitchToggled => change.GlobalKillSwitchActive
            ? (
               "flag.global_kill_switch.activated",
               _options.KillSwitchSeverity,
               "ACTIVATED GLOBAL emergency kill switch across all flags.")
            : (
               "flag.global_kill_switch.deactivated",
               AuditSeverity.Warning,
               "Cleared GLOBAL emergency kill switch."),

         FlagChangeKind.Reloaded => (
            "flag.store.reloaded",
            AuditSeverity.Info,
            string.Create(CultureInfo.InvariantCulture, $"Reloaded flag snapshot (v{change.Version}) from '{change.Source ?? "unknown"}'.")),

         _ => (
            "flag.changed",
            _options.DefaultSeverity,
            string.Create(CultureInfo.InvariantCulture, $"Changed flag '{change.FlagKey}'."))
      };

   private static void WriteFields(ref AuditExtraFieldsWriter fields, FlagChangeEvent change)
   {
      fields.Add("flagKey", change.FlagKey);
      fields.Add("namespace", change.Namespace);
      fields.Add("changeKind", change.Kind.ToFastString());
      fields.Add("version", change.Version);
      fields.Add("globalKillSwitch", change.GlobalKillSwitchActive);

      if (change.Source is not null)
      {
         fields.Add("source", change.Source);
      }

      if (change.Reason is not null)
      {
         fields.Add("reason", change.Reason);
      }

      if (change.Previous is not null)
      {
         fields.Add("previousEnabled", change.Previous.Enabled);
         fields.Add("previousKillSwitch", change.Previous.KillSwitchActive);
         fields.Add("previousValue", change.Previous.FallthroughValue.ToInvariantString());
         fields.Add("previousVersion", change.Previous.Version);
      }

      if (change.Current is not null)
      {
         fields.Add("currentEnabled", change.Current.Enabled);
         fields.Add("currentKillSwitch", change.Current.KillSwitchActive);
         fields.Add("currentValue", change.Current.FallthroughValue.ToInvariantString());
         fields.Add("currentRuleCount", change.Current.Rules.Count);
         fields.Add("currentVersion", change.Current.Version);

         if (change.Current.FallthroughRolloutBasisPoints.HasValue)
         {
            fields.Add("currentRolloutBasisPoints", change.Current.FallthroughRolloutBasisPoints.Value);
         }
      }
   }
}
