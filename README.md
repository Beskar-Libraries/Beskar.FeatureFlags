<p align="center">
   <img src="https://raw.githubusercontent.com/Beskar-Libraries/Beskar.FeatureFlags/main/Resources/banner.png" alt="Beskar.FeatureFlags" width="100%" />
</p>
<p align="center">
   Fast, <code>.NET 11</code> native, zero-allocation feature flags &amp; live configuration engine.<br/>
   Built for modern <code>C#</code> with compile-time source generation, deterministic Murmur3/FNV-1a rollouts, targeting rules, instant kill switches, EF Core persistence, retained MQTT v5.0 cluster sync, and automatic <code>Beskar.Audit</code> trails.<br/>
   NativeAOT-compatible core with lock-free <code>FrozenDictionary</code> hot-path reads.<br/><br/>
   <a href="#about">About</a>
   ·
   <a href="#nuget-packages-overview">NuGet Packages</a>
   ·
   <a href="#quick-start">Quick Start</a>
   ·
   <a href="#roslyn-source-generator">Source Generator</a>
   ·
   <a href="#stores--adapters-comparison">Stores &amp; Adapters</a>
   ·
   <a href="#examples">Examples</a>
   ·
   <a href="#documentation">Documentation</a>
   ·
   <a href="#performance-benchmarks">Performance</a>
</p>
<br/>

---
<br/>

![.NET 11](https://img.shields.io/badge/.NET-11.0-blueviolet)
![Code Poetry](https://img.shields.io/badge/code-is_poetry-orange)
![Issues](https://img.shields.io/github/issues/Beskar-Libraries/Beskar.FeatureFlags)
![Repo Size](https://img.shields.io/github/repo-size/Beskar-Libraries/Beskar.FeatureFlags.svg)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](https://raw.githubusercontent.com/Beskar-Libraries/Beskar.FeatureFlags/main/LICENSE.md)

## About

- Built for **.NET 11**, NativeAOT-ready, and reflection-free on the hot path.
- **Fast**: `6.36 ns` / **157M ops/s** (`0 B`) typed flag reads, `66 ns` 25% rollouts (`0 B`), and `18.6 µs` signed MQTT v5.0 cluster pushes.
- **Source-generated**: `[FlagSet]`, `[FeatureFlag]`, and `[LiveConfig]` generate typed accessors, value clamping, catalog seeding, and `Ops.*` mutators for primitives, `decimal`, `TimeSpan`, `DateTimeOffset`, JSON, and enums.
- **Scales from single binary to cluster**: In-memory or hot-reloading JSON files locally, EF Core for shared SQL storage, and retained MQTT v5.0 topics with HMAC-SHA256 verification for instant cluster-wide kill switches.
- **Auditable**: Optional `Beskar.Audit` adapter logs every flag change and kill switch into a SHA-256 hash chain.

---

## NuGet Packages Overview

| Package / Project | Description | NuGet Link |
| :--- | :--- | :--- |
| **Beskar.FeatureFlags** | Core evaluation engine, deterministic bucketers, targeting rules, kill switches, JSON codec, built-in stores, DI extensions, and bundled Roslyn source generator. | [![NuGet Version](https://img.shields.io/nuget/v/Beskar.FeatureFlags.svg)](https://www.nuget.org/packages/Beskar.FeatureFlags/) |
| **Beskar.FeatureFlags.Contracts** | Lightweight zero-reflection contracts: `[FlagSet]`, `[FeatureFlag]`, `[LiveConfig]`, `FlagValue`, `FlagContext`, `FlagDefinition`, enums, and interfaces. | [![NuGet Version](https://img.shields.io/nuget/v/Beskar.FeatureFlags.Contracts.svg)](https://www.nuget.org/packages/Beskar.FeatureFlags.Contracts/) |
| **Beskar.FeatureFlags.EntityFrameworkCore** | Durable EF Core store (`BeskarFeatureFlagsDbContext` or custom `DbContext`) combining relational persistence with lock-free cached `FrozenDictionary` reads and revision-checked refresh/polling. | [![NuGet Version](https://img.shields.io/nuget/v/Beskar.FeatureFlags.EntityFrameworkCore.svg)](https://www.nuget.org/packages/Beskar.FeatureFlags.EntityFrameworkCore/) |
| **Beskar.FeatureFlags.Mqtt** | Sub-millisecond cluster sync over retained MQTT v5.0 topics (`Beskar.Mqtt`) with late-joiner auto-hydration, 0-byte tombstones, and topic-bound HMAC-SHA256 broker governance. | [![NuGet Version](https://img.shields.io/nuget/v/Beskar.FeatureFlags.Mqtt.svg)](https://www.nuget.org/packages/Beskar.FeatureFlags.Mqtt/) |
| **Beskar.FeatureFlags.Audit** | Automatic `Beskar.Audit` observer recording flag lifecycle changes and `[Critical]` kill switches with optional custom `MessageFormatter`. | [![NuGet Version](https://img.shields.io/nuget/v/Beskar.FeatureFlags.Audit.svg)](https://www.nuget.org/packages/Beskar.FeatureFlags.Audit/) |

---

## Quick Start

### 1. Declare a Compile-Time `[FlagSet]`

```csharp
using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

[FlagSet(Prefix = "commerce", Namespace = "prod")]
public sealed partial class CommerceFlags
{
   [FeatureFlag("express-checkout", DefaultValue = false, BucketAttribute = "tenantId")]
   public partial bool IsExpressCheckoutEnabled(FlagContext? context = null);

   [LiveConfig("max-cart-items", DefaultValue = 50, MinValue = 5, MaxValue = 250)]
   public partial int MaxCartItems(FlagContext? context = null);

   [LiveConfig("platform-fee", DefaultValue = "0.025", MinValue = 0.0, MaxValue = 0.15)]
   public partial decimal PlatformFee(FlagContext? context = null);

   [LiveConfig("upstream-timeout", DefaultValue = "00:00:05", MinValue = 500, MaxValue = 30000)]
   public partial TimeSpan UpstreamTimeout(FlagContext? context = null);
}
```

### 2. Wire Up Stores, Cluster Sync & Auditing

```csharp
services.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite("Data Source=flags.db"));

services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder)
   .AddInMemorySink();

services.AddBeskarFeatureFlags()
   .UseEfCoreStore<BeskarFeatureFlagsDbContext>()      // or .UseJsonFileStore("flags.json")
   .UseEnvironmentOverrides("BESKAR_FLAG_")            // optional 12-factor overrides
   .AddFlagSet<CommerceFlags>()
   .UseBeskarAudit()
   .UseMqttClusterSync(mqttClient, o =>
   {
      o.Namespace = "prod";
      o.HmacSecret = clusterSecret;
   });
```

### 3. Evaluate at 150M+ ops/s & Engage Instant Kill Switches

```csharp
var ctx = new FlagContext { UserId = "u-42", TenantId = "acme", Region = "eu-central", AppVersion = "2.8.0" };

if (flags.IsExpressCheckoutEnabled(ctx))
{
   var fee = flags.PlatformFee(ctx);
   var timeout = flags.UpstreamTimeout(ctx);
}

// Instant emergency kill switch (persists to DB, pushes over MQTT v5.0, logs [Critical] to Beskar.Audit)
await CommerceFlags.Ops.KillIsExpressCheckoutEnabledAsync(
   store,
   active: true,
   FlagMutationContext.By("oncall-sre", "Payment gateway 5xx spike"));
```

---

## Roslyn Source Generator

`Beskar.FeatureFlags.Generator` targets `netstandard2.0` (self-contained, zero unpackaged runtime dependencies) and runs automatically when you reference `Beskar.FeatureFlags`.

For every `[FlagSet]` partial type it generates:
- `Keys.<Name>` — compile-time flag key constants.
- `Defaults.<Name>` — compile-time defaults (`const` or `static readonly` for `TimeSpan`/`DateTimeOffset`).
- `Catalog` (`IFlagCatalog`) — metadata descriptors and `SeedMissingDefaultsAsync(store)`.
- `Create(IFlagEvaluator)` (`IFlagSet<TSelf>`) — reflection-free NativeAOT factory.
- `<Name>(ctx)` and `Evaluate<Name>(ctx)` — typed evaluation with numeric/`TimeSpan` bounds clamping and zero-reflection enum parsing.
- `Ops.Set<Name>Async`, `Ops.Kill<Name>Async`, and `Ops.Rollout<Name>Async`.
- Compile-time diagnostics **`BF0001`–`BF0009`** catching non-partial containers/enclosing types, duplicate/invalid keys, unsupported types, bad defaults, invalid bounds, and conflicting attributes.

---

## Stores & Adapters Comparison

| Component | Best For | Hot-Path Read | Durability / Distribution |
| :--- | :--- | :--- | :--- |
| **`InMemoryFlagStore`** | Tests, ephemeral services, in-process flags | Lock-free `FrozenDictionary` (~6 ns, 0 B) | Process memory |
| **`JsonFileFlagStore`** | Single-binary apps & local dev hot reload | Lock-free `FrozenDictionary` (~6 ns, 0 B) | Atomic `.tmp` JSON file + `FileSystemWatcher` |
| **`EnvironmentVariableFlagStore`** | 12-factor / Docker / Kubernetes overrides | Lock-free `FrozenDictionary` | Process env vars (`BESKAR_FLAG_*`) |
| **`CompositeFlagStore`** | Multi-layer override chains (Env -> DB -> Defaults) | Cached merged `FrozenDictionary` | Delegates to ordered child layers |
| **`EfCoreFlagStore<TContext>`** | Shared relational truth (Postgres, SQL Server, SQLite) | Lock-free `FrozenDictionary` (~7 ns, 0 B) | Transactional EF Core + single-row revision refresh/polling |
| **`MqttFlagClusterSync`** | Sub-millisecond multi-node push & kill switches | Local store snapshot | Retained MQTT v5.0 topics + HMAC-SHA256 broker governance |
| **`AuditingFlagChangeObserver`** | Compliance, incident forensics & change tracking | Async write observer | Tamper-evident `Beskar.Audit` SHA-256 hash chain |

---

## Examples

Runnable end-to-end samples live in [`Examples/`](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/tree/main/Examples):

- [**Core**](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/tree/main/Examples/Beskar.FeatureFlags.Example.Core): All value kinds (`bool`, `int`, `decimal`, `TimeSpan`, `DateTimeOffset`, `enum`, NativeAOT JSON), JSON file + env override layering, 25% rollout, 50/30/20 A/B split, ambient context, and live change stream.
- [**Entity Framework Core**](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/tree/main/Examples/Beskar.FeatureFlags.Example.EntityFrameworkCore): Admin + independent worker services sharing SQLite via `BeskarFeatureFlagsDbContext`, single-row revision checks, kill-switch refresh, and direct DB queries.
- [**MQTT v5.0 Cluster Sync**](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/tree/main/Examples/Beskar.FeatureFlags.Example.Mqtt): Embedded `Beskar.Mqtt` v5.0 broker, live retained push, late-joiner auto-hydration, rogue unsigned publish blocked by `MqttFlagServerGovernance`, and cluster kill switch.
- [**Full Stack (EF Core + MQTT + Beskar.Audit)**](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/tree/main/Examples/Beskar.FeatureFlags.Example.Audit): SQLite persistence, retained MQTT v5.0 broadcast, custom `MessageFormatter`, `[Critical]` kill-switch audit event, and `AuditChainVerifier` SHA-256 proof.

---

## Documentation

Detailed reference guides live in [`Documentation/`](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/blob/main/Documentation/README.md):

- **Core Guides**
  - [Source Generator & Flag Sets](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/blob/main/Documentation/Core/Source-Generator-And-FlagSets.md)
  - [Targeting, Rollouts & Kill Switches](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/blob/main/Documentation/Core/Targeting-Rollouts-And-KillSwitches.md)
  - [Stores & Layering](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/blob/main/Documentation/Core/Stores-And-Layering.md)
  - [Context, Streaming & Telemetry](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/blob/main/Documentation/Core/Context-Streaming-And-Telemetry.md)
- **Adapter Guides**
  - [Entity Framework Core](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/blob/main/Documentation/Adapters/EntityFrameworkCore.md)
  - [MQTT (`Beskar.Mqtt` v5.0)](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/blob/main/Documentation/Adapters/Mqtt.md)
  - [Audit (`Beskar.Audit`)](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/blob/main/Documentation/Adapters/Audit.md)

---

## Performance Benchmarks

Engineered from the ground up for lock-free zero-allocation reads and sub-millisecond cluster convergence.

> [!NOTE]
> **Computer Specs:**<br/>
> CPU: AMD Ryzen 9 9950X3D2 (16 cores / 32 threads),
> Memory: 64 GB DDR5,
> Runtime: `.NET 11.0.0` (`X64 RyuJIT x86-64-v4`)
>
> **Method:** BenchmarkDotNet `ShortRun` (`[MemoryDiagnoser]`), local SQLite WAL and embedded `Beskar.Mqtt` v5.0 broker.<br/>
> **Note:** Reproduce via [`Benchmarks/`](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/tree/main/Benchmarks).

### Core Engine, Source Generator & Bucketing

| Operation | Mean | Effective Rate | Allocated |
| :--- | ---: | :--- | ---: |
| **Typed `bool` Fast Path** (`[FeatureFlag]`) | 6.36 ns | **157.3M evals/s** | **0 B** |
| **Typed `TimeSpan` Clamped** (`[LiveConfig]`) | 9.23 ns | **108.4M evals/s** | **0 B** |
| **Typed `decimal` Clamped** (`[LiveConfig]`) | 14.60 ns | **68.5M evals/s** | **0 B** |
| **Typed `enum` Zero-Reflection** | 17.12 ns | **58.4M evals/s** | **0 B** |
| **Murmur3 / FNV-1a Bucketer** (`0..9999` bp) | 19.73 ns | **50.7M hashes/s** | **0 B** |
| **Global Kill Switch** | 32.10 ns | **31.2M evals/s** | **0 B** |
| **Per-Flag Kill Switch** | 33.72 ns | **29.7M evals/s** | **0 B** |
| **Multivariate 3-Way A/B Split** | 56.89 ns | **17.6M evals/s** | **0 B** |
| **Deterministic 25% Rollout** | 66.08 ns | **15.1M evals/s** | **0 B** |
| **Multi-Condition + SemVer Targeting Rule** | 93.45 ns | **10.7M evals/s** | **0 B** |
| **NativeAOT Typed JSON** (`EvaluateJson<T>`) | 140.86 ns | **7.10M evals/s** | 160 B |
| **JSON Codec Serialize** (`FlagJsonCodec`) | 543.4 ns | **1.84M defs/s** | 744 B |
| **JSON Codec Deserialize** (`FlagJsonCodec`) | 1.12 µs | **893K defs/s** | 1.72 KB |

### Adapters (EF Core, MQTT v5.0 & Beskar.Audit)

| Adapter / Operation | Mean | Effective Rate | Allocated |
| :--- | ---: | :--- | ---: |
| **EF Core Hot-Path Read** (cached `FrozenDictionary`, 0 DB hits) | 7.34 ns | **136.3M evals/s** | **0 B** |
| **EF Core No-Op Refresh** (single-row `StateVersion` check) | 39.0 µs | **25.6K checks/s** | 62.3 KB |
| **EF Core Direct Lookup** (`FindInDatabaseAsync`, SQLite WAL) | 48.1 µs | **20.8K lookups/s** | 65.4 KB |
| **EF Core Transactional Write** (`SetAsync`, SQLite WAL) | 210.8 µs | **4.74K writes/s** | 105.0 KB |
| **MQTT HMAC-SHA256 Sign / Verify** (topic-bound) | 310.0 ns / 481.0 ns | **3.23M / 2.08M ops/s** | **0 B** |
| **MQTT End-to-End Signed Push — Memory** (Node A -> Broker -> Node B) | 18.6 µs | **53.9K pushes/s** | 16.2 KB |
| **MQTT End-to-End Signed Push — TCP** (Node A -> Broker -> Node B) | 67.3 µs | **14.9K pushes/s** | 16.1 KB |
| **Audited Flag Mutation + `Beskar.Audit` SHA-256 Chain** | 1.80 µs | **555K mutations/s** | 2.25 KB |

---

## Key Aspects

- **Lock-Free Snapshot Architecture**: Writes rebuild an immutable `FrozenDictionary<string, FlagDefinition>` and swap via `Volatile.Write`, giving readers zero contention and zero allocations.
- **Zero-Boxing Tagged Value Union**: All 10 `FlagValueKind`s (`Boolean`, `Int32`, `Int64`, `Double`, `Decimal`, `String`, `TimeSpan`, `DateTimeOffset`, `Json`, `None`) fit in a compact `readonly struct` with explicit `CultureInfo.InvariantCulture` formatting.
- **Security First**: Topic-bound HMAC-SHA256 signatures verified via `CryptographicOperations.FixedTimeEquals`, sensitive key buffers zeroed on dispose, and broker-level publish interception failing closed on unauthorized updates.
- **Native OpenTelemetry & Observability**: `Meter("Beskar.FeatureFlags")` counters, lock-free atomic snapshots, and reactive `IAsyncEnumerable<FlagChangeEvent>` streaming.

---

## License

Beskar.FeatureFlags is free and open-source software licensed under the [MIT License](https://github.com/Beskar-Libraries/Beskar.FeatureFlags/blob/main/LICENSE.md).

Disclaimer: Beskar.FeatureFlags is an independent, free, open-source software project and is not affiliated with, endorsed by, or sponsored by The Walt Disney Company or Lucasfilm Ltd.
