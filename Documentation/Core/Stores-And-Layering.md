# Stores & Layering

All stores expose lock-free reads via immutable `FlagSnapshot` (`FrozenDictionary<string, FlagDefinition>` swapped atomically with `Volatile.Write`).

## Built-In Stores

| Store | Mode | Notes |
| :--- | :--- | :--- |
| `InMemoryFlagStore` | Mutable | Default store. Copy-on-write snapshot swap; dispatches `IFlagChangeObserver`s on writes. |
| `JsonFileFlagStore` | Mutable | Single-binary persistence using `FlagJsonCodec`, atomic `.tmp` write-and-move, and debounced `FileSystemWatcher` hot reload. |
| `EnvironmentVariableFlagStore` | Read-only | 12-factor / Docker overrides. Maps `BESKAR_FLAG_APP__MAX_ITEMS=50` -> `app.max-items` (`__` -> `.`, `_` -> `-`). Supports `BESKAR_FLAG_GLOBAL_KILL_SWITCH=true`. |
| `CompositeFlagStore` | Read-only | Merges ordered layers (first match wins) into a cached `FlagSnapshot` invalidated only when a layer version changes. |

## Dependency Injection

```csharp
services.AddBeskarFeatureFlags(options =>
   {
      options.BucketerAlgorithm = FlagRolloutAlgorithm.MurmurFnv32;
      options.EnableMetrics = true;
   })
   .UseJsonFileStore("config/flags.json", o => o.DebounceMilliseconds = 75)
   .UseEnvironmentOverrides("BESKAR_FLAG_")
   .AddFlagSet<CommerceFlags>();
```

## Reflection-Free JSON Codec

`FlagJsonCodec` uses `Utf8JsonReader` / `Utf8JsonWriter` backed by `Beskar.Memory.Pools.DisposableObjectPool<T>` for NativeAOT-safe serialization of all 10 `FlagValueKind`s:

```csharp
var bytes = FlagJsonCodec.SerializeDefinition(definition);
FlagJsonCodec.TryDeserializeDefinition(bytes, out var parsed);
```

For structured JSON payloads (`FlagValueKind.Json`), pass a `System.Text.Json` source-generated `JsonTypeInfo<T>`:

```csharp
var policy = evaluator.EvaluateJson("api.rate-limit", AppJsonContext.Default.RateLimitPolicy, defaultPolicy, ctx);
```
