# Context, Streaming & Telemetry

## Ambient Context (`FlagAmbientContext`)

Propagate request/tenant identity across async call chains without threading `FlagContext` through every method:

```csharp
using (FlagAmbientContext.BeginScope(FlagContext.ForUser(userId, tenantId)))
{
   var enabled = flags.IsExpressCheckoutEnabled();
}
```

An explicit `FlagContext` parameter passed to an evaluation method takes precedence over `FlagAmbientContext.Current`.

## Context Enrichers (`IFlagContextEnricher`)

Register enrichers to stamp environment, region, or deployment version automatically before every evaluation:

```csharp
builder.AddContextEnricher<DeploymentContextEnricher>();
```

## Live Change Stream (`IFlagChangeStream`)

Subscribe reactively to real-time flag updates, rollouts, and kill switches via `FlagChangeHub`:

```csharp
await foreach (var change in stream.WatchAsync("commerce.express-checkout", ct))
{
   Console.WriteLine($"{change.Kind} v{change.Version} by {change.Actor}");
}
```

Pass `flagKeyFilter: null` to watch all flags (global kill-switch events with `FlagKey == "*"` are always delivered).

## Custom Change Observers (`IFlagChangeObserver`)

Implement `IFlagChangeObserver` (used internally by `FlagChangeHub`, `MqttFlagClusterSync`, and `AuditingFlagChangeObserver`) to hook webhooks, cache invalidation, or custom alerts:

```csharp
builder.AddChangeObserver<MyWebhookObserver>();
```

## Metrics (`FlagMetrics`)

Emits OpenTelemetry counters on `Meter("Beskar.FeatureFlags")`:
* `beskar.feature_flags.evaluations`
* `beskar.feature_flags.kill_switch_hits`
* `beskar.feature_flags.mutations`

Call `metrics.CaptureSnapshot()` for lock-free atomic counters (`TotalEvaluations`, `RuleMatches`, `RolloutEvaluations`, `KillSwitchHits`, `MissingFlags`, `Mutations`).
