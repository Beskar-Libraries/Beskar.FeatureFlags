# Beskar.FeatureFlags Documentation

Concise reference guides for `Beskar.FeatureFlags` (`.NET 11`, NativeAOT-ready).

## Core
* [Source Generator & Flag Sets](Core/Source-Generator-And-FlagSets.md) — `[FlagSet]`, `[FeatureFlag]`, `[LiveConfig]`, all 10 value kinds, clamping, enums, `Ops.*`, diagnostics `BF0001`–`BF0008`.
* [Targeting, Rollouts & Kill Switches](Core/Targeting-Rollouts-And-KillSwitches.md) — `FlagContext`, 15 rule operators, SemVer, Murmur/FNV bucketing, multivariate splits, schedules, prerequisites, per-flag & global kill switches.
* [Stores & Layering](Core/Stores-And-Layering.md) — `InMemoryFlagStore`, `JsonFileFlagStore`, `CompositeFlagStore`, `EnvironmentVariableFlagStore`, `FlagJsonCodec`, DI setup.
* [Context, Streaming & Telemetry](Core/Context-Streaming-And-Telemetry.md) — `FlagAmbientContext`, `IFlagContextEnricher`, `IFlagChangeStream`, `IFlagChangeObserver`, `FlagMetrics`.

## Adapters
* [Entity Framework Core](Adapters/EntityFrameworkCore.md) — durable relational storage (`BeskarFeatureFlagsDbContext` or custom `DbContext`), lock-free cached reads, revision-checked refresh, polling.
* [MQTT (`Beskar.Mqtt` v5.0)](Adapters/Mqtt.md) — sub-millisecond retained topic sync, late-joiner hydration, tombstones, HMAC-SHA256 signing, broker governance.
* [Audit (`Beskar.Audit`)](Adapters/Audit.md) — automatic tamper-evident audit trails, kill-switch `Critical` severity, custom `MessageFormatter`.
