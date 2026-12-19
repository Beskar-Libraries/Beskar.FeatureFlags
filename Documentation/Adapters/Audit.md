# Audit Adapter (`Beskar.Audit`)

`Beskar.FeatureFlags.Audit` connects any `Beskar.FeatureFlags` mutable store directly to `Beskar.Audit`'s `IAuditRecorder` so every flag creation, update, rollout change, deletion, and emergency kill-switch toggle produces a tamper-evident audit trail.

## Event Codes & Severities

| Change | Event Code | Default Severity |
| :--- | :--- | :--- |
| Flag created | `flag.created` | `AuditSeverity.Notice` |
| Flag / rollout updated | `flag.updated` | `AuditSeverity.Notice` |
| Flag deleted | `flag.deleted` | `AuditSeverity.Warning` |
| Per-flag kill switch ON / OFF | `flag.kill_switch.activated` / `flag.kill_switch.deactivated` | `AuditSeverity.Critical` / `Warning` |
| Global kill switch ON / OFF | `flag.global_kill_switch.activated` / `flag.global_kill_switch.deactivated` | `AuditSeverity.Critical` / `Warning` |
| Store reloaded | `flag.store.reloaded` | `AuditSeverity.Info` |

Each record partitions by `ScopeType = "flags"` and `ScopeId = change.Namespace`, attaching structured zero-boxing extra fields (`flagKey`, `namespace`, `changeKind`, `version`, `globalKillSwitch`, `source`, `reason`, `previous*`, `current*`, `currentRolloutBasisPoints`).

## Setup & Custom Message Formatter

```csharp
services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder)
   .AddInMemorySink(); // or File / EF Core / PostgreSQL / MQTT sink

services.AddBeskarFeatureFlags()
   .UseBeskarAudit(o =>
   {
      o.Category = "FeatureFlags";
      o.KillSwitchSeverity = AuditSeverity.Critical;
      o.AuditRemoteClusterChanges = false; // avoids duplicate logs across MQTT nodes
      o.AuditInternalRefreshes = false;    // skips EF Core startup/poll sync noise
      o.MessageFormatter = change => change.Kind == FlagChangeKind.KillSwitchToggled
         ? $"[EMERGENCY] {change.Actor ?? "system"} killed '{change.FlagKey}': {change.Reason}"
         : null; // returning null falls back to the built-in default message
   });
```
