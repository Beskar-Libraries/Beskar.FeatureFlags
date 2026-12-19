# Source Generator & Flag Sets

`Beskar.FeatureFlags.Generator` scans `[FlagSet]` partial types at compile time and emits strongly-typed, zero-reflection evaluation methods, `Keys`, `Defaults`, `IFlagCatalog`, `IFlagSet<TSelf>`, and `Ops.*` helpers.

## `[FeatureFlag]` vs `[LiveConfig]`

* **`[FeatureFlag]`**: release toggles, canary rollouts, and A/B experiments (defaults `BucketAttribute = "userId"`; boolean defaults seed `Enabled = default, OffValue = false, FallthroughValue = true`).
* **`[LiveConfig]`**: runtime tuning knobs with optional numeric/`TimeSpan` millisecond clamping (`MinValue`/`MaxValue`), structured JSON (`IsJson = true`), and `BucketAttribute = "tenantId"`.

## Supported Types

`bool`, `int`, `long`, `double`, `decimal`, `string`, `TimeSpan`, `DateTimeOffset`, `string` (`IsJson = true`), and any `enum` (compiled into a zero-reflection string/int parser).

```csharp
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

   [LiveConfig("sunset-at", DefaultValue = "2027-06-01T00:00:00Z")]
   public partial DateTimeOffset SunsetAt(FlagContext? context = null);

   [LiveConfig("rate-limit", DefaultValue = "{\"rps\":100}", IsJson = true)]
   public partial string RateLimitJson(FlagContext? context = null);

   [LiveConfig("pricing-tier", DefaultValue = PricingTier.Standard)]
   public partial PricingTier PricingTier(FlagContext? context = null);
}
```

## Generated Members

* `CommerceFlags.Keys.<Member>` — compile-time string constants (`"commerce.express-checkout"`).
* `CommerceFlags.Defaults.<Member>` — `const` (or `static readonly` for `TimeSpan`/`DateTimeOffset`).
* `CommerceFlags.Catalog` — `IFlagCatalog` with `Descriptors` and `SeedMissingDefaultsAsync(store)`.
* `CommerceFlags.Create(IFlagEvaluator)` — NativeAOT factory used by `builder.AddFlagSet<CommerceFlags>()`.
* `flags.<Member>(ctx)` & `flags.Evaluate<Member>(ctx)` — value-only or full `FlagEvaluation<T>` (`Reason`, `VariantKey`, `RuleId`, `FlagVersion`).
* `CommerceFlags.Ops.Set<Member>Async`, `Kill<Member>Async`, `Rollout<Member>Async`.

## Diagnostics

| ID | Condition |
| :--- | :--- |
| `BF0001` | `[FlagSet]` container is not declared `partial`. |
| `BF0002` | Duplicate resolved flag key inside the same `[FlagSet]`. |
| `BF0003` | Empty key or unsupported characters (allowed: ASCII letters, digits, `.`, `-`, `_`, `:`, `/`). |
| `BF0004` | Unsupported method return type. |
| `BF0005` | `DefaultValue` cannot be converted to the declared return type. |
| `BF0006` | Method is static, generic, non-partial, returns `void`, or has invalid parameters. |
| `BF0007` | `[LiveConfig]` `MinValue` is greater than `MaxValue`. |
| `BF0008` | Both `[FeatureFlag]` and `[LiveConfig]` applied to the same method. |
| `BF0009` | Enclosing type of a nested `[FlagSet]` is not declared `partial`. |
