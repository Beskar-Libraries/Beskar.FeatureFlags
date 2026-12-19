# Targeting, Rollouts & Kill Switches

## Evaluation Order

1. **Global Kill Switch** (`FlagEvaluationReason.GlobalKillSwitch`)
2. **Flag Lookup** (`FlagEvaluationReason.FlagNotFound`)
3. **Per-Flag Kill Switch** (`FlagEvaluationReason.KillSwitch`)
4. **Enabled State** (`FlagEvaluationReason.Disabled`)
5. **Schedule Window** (`FlagEvaluationReason.ScheduleInactive` via injected `TimeProvider`)
6. **Prerequisites** (`FlagEvaluationReason.PrerequisiteFailed`, cycle-guarded to depth 8)
7. **Ordered Targeting Rules** (first matching rule wins; all conditions inside a rule are logical AND)
8. **Fallthrough** (weighted multivariate variants -> percentage rollout -> static fallthrough value)

Flags with `IsFastFallthrough == true` bypass context lookup and rule scanning completely (~6 ns, 0 B).

## `FlagContext`

Well-known attributes resolve via span comparisons with zero allocations (`userId`, `tenantId`, `env`/`environment`, `region`, `version`/`appVersion`, `sessionId`), with custom key-value fallback via `AlternateLookup<ReadOnlySpan<char>>`:

```csharp
var ctx = new FlagContext
{
   UserId = "u-42",
   TenantId = "acme",
   Region = "eu-central",
   AppVersion = "2.8.0"
}.WithAttribute("plan", "enterprise");
```

## Rule Operators (`FlagRuleOperator`)

`Equals`, `NotEquals`, `In`, `NotIn`, `StartsWith`, `EndsWith`, `Contains`, `GreaterThan`, `GreaterThanOrEqual`, `LessThan`, `LessThanOrEqual`, `SemVerAtLeast`, `SemVerBelow`, `Exists`, `NotExists`.

Helper factories exist on `FlagCondition` (`Equal`, `NotEqual`, `InSet`, `NotInSet`, `StartsWith`, `EndsWith`, `Contains`, `GreaterThan`, `GreaterThanOrEqual`, `LessThan`, `LessThanOrEqual`, `SemVerAtLeast`, `SemVerBelow`, `Exists`, `NotExists`).

## Deterministic Bucketing (`IFlagBucketer`)

* Default: `MurmurFnvFlagBucketer` — UTF-8 span FNV-1a + Murmur3 `fmix32` finalizer mapping `"{salt ?? flagKey}:{subjectKey}"` to `[0, 9999]` basis points (`100` = `1%`, `2500` = `25%`).
* Alternate built-in: `Fnv1aFlagBucketer` (select via `FlagOptions.BucketerAlgorithm` or replace with `builder.UseBucketer<T>()`).
* Independent per flag by default; set `FlagDefinition.BucketingSalt` to coordinate or re-randomize cohorts.

## Multivariate Splits & Kill Switches

```csharp
await store.SetAsync(new FlagDefinition
{
   Key = "search.model",
   ValueKind = FlagValueKind.String,
   Enabled = true,
   OffValue = "bm25",
   FallthroughValue = "bm25",
   FallthroughVariants =
   [
      new FlagVariantWeight { VariantKey = "control", Value = "bm25", WeightBasisPoints = 5000 },
      new FlagVariantWeight { VariantKey = "neural", Value = "dense-v1", WeightBasisPoints = 3000 },
      new FlagVariantWeight { VariantKey = "hybrid", Value = "hybrid-v2", WeightBasisPoints = 2000 }
   ]
});

await store.SetKillSwitchAsync("search.model", active: true, FlagValue.FromString("bm25"), FlagMutationContext.By("sre", "Latency"));
await store.SetGlobalKillSwitchAsync(active: true, FlagMutationContext.By("ic", "Emergency freeze"));
```
