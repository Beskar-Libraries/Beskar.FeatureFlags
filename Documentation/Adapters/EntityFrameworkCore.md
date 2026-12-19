# Entity Framework Core Adapter

`Beskar.FeatureFlags.EntityFrameworkCore` persists feature flags and global kill-switch state in any EF Core relational database (PostgreSQL, SQL Server, SQLite, MySQL) while serving hot-path reads from a lock-free `FrozenDictionary` cache (~7 ns, 0 DB hits).

## Schema

Two tables configured via dedicated `IEntityTypeConfiguration<T>` classes:
* **`beskar_flags`** (`FlagRecordEntity`): `Key` (PK), `Namespace` (indexed), `ValueKind`, `Enabled`, `KillSwitchActive`, `FallthroughValueText` (SQL-readable), `DefinitionJson` (full rules/rollouts/variants), `Description`, `Version` (concurrency token), `UpdatedAtUtc` (indexed), `UpdatedBy`.
* **`beskar_flag_state`** (`FlagSystemStateEntity`): singleton `"global"` row storing `GlobalKillSwitchActive` and monotonic `StateVersion` for fast single-row change detection.

## Registration (Standalone or Existing `DbContext`)

Works safely under `ValidateScopes = true` with either `AddDbContextFactory<TContext>()` (recommended) or standard scoped `AddDbContext<TContext>()`:

```csharp
services.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseNpgsql(connectionString));

services.AddBeskarFeatureFlags()
   .UseEfCoreStore<BeskarFeatureFlagsDbContext>(o =>
   {
      o.Schema = "flags";
      o.PollInterval = TimeSpan.FromSeconds(5); // optional DB polling if not using MQTT
   })
   .AddFlagSet<BillingFlags>();
```

To embed the tables inside your existing application `DbContext`:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
   base.OnModelCreating(modelBuilder);
   modelBuilder.ApplyBeskarFeatureFlagsConfiguration(new FlagEfCoreOptions { Schema = "app" });
}
```

## Startup Hydration, Refresh & Direct Queries

```csharp
var store = provider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();

await store.InitializeAsync();                         // loads snapshot + starts optional PollInterval
var changed = await store.RefreshFromDatabaseAsync();  // 1-row StateVersion check; reloads only if changed
var flag = await store.FindInDatabaseAsync("billing.fee-rate");
var all = await store.LoadAllFromDatabaseAsync();
```

## Combining with MQTT & Audit

Because `EfCoreFlagStore<TContext>` implements `IObservableFlagStore`, chaining `.UseMqttClusterSync(...)` and `.UseBeskarAudit()` persists writes transactionally to the database, pushes live updates to peer nodes over MQTT v5.0 (without redundant peer DB writes when `PersistRemoteMqttUpdates = false`), and records every change in `Beskar.Audit`.
