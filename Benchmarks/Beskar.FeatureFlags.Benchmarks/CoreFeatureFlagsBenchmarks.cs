using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using Beskar.FeatureFlags.Bucketing;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Serialization;
using Beskar.FeatureFlags.Stores;

namespace Beskar.FeatureFlags.Benchmarks;

[ShortRunJob]
[MemoryDiagnoser]
public class CoreFeatureFlagsBenchmarks
{
   private static readonly BenchRateLimit DefaultRateLimit = new(100, "fixed");

   private InMemoryFlagStore _store = null!;
   private InMemoryFlagStore _killedStore = null!;
   private FlagEvaluator _evaluator = null!;
   private FlagEvaluator _killedEvaluator = null!;
   private BenchFlags _flags = null!;
   private FlagContext _vipContext = null!;
   private FlagDefinition _sampleDefinition = null!;
   private byte[] _serializedDefinition = null!;

   [GlobalSetup]
   public void Setup()
   {
      _store = new InMemoryFlagStore();
      _killedStore = new InMemoryFlagStore();
      _evaluator = new FlagEvaluator(_store);
      _killedEvaluator = new FlagEvaluator(_killedStore);
      _flags = BenchFlags.Create(_evaluator);

      _vipContext = new FlagContext
      {
         UserId = "user-42",
         TenantId = "acme-corp",
         Region = "eu-central",
         AppVersion = "2.8.1",
         Environment = "prod"
      };

      BenchFlags.Catalog.SeedMissingDefaultsAsync(_store).AsTask().GetAwaiter().GetResult();
      BenchFlags.Ops.SetFastBoolAsync(_store, true).AsTask().GetAwaiter().GetResult();
      BenchFlags.Ops.SetTierAsync(_store, BenchTier.Enterprise).AsTask().GetAwaiter().GetResult();

      _store.SetAsync(FlagDefinition.CreateBoolean("bench.rollout25", true).WithRolloutPercentage(25d)).AsTask().GetAwaiter().GetResult();

      _sampleDefinition = new FlagDefinition
      {
         Key = "bench.targeted",
         Namespace = "prod",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         KillSwitchValue = FlagValue.False,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.False,
         Rules =
         [
            new FlagRule
            {
               Id = "eu-vip",
               ServeValue = FlagValue.True,
               VariantKey = "vip",
               Conditions =
               [
                  FlagCondition.Equal("region", "eu-central"),
                  FlagCondition.InSet("tenantId", ["acme-corp", "globex"]),
                  FlagCondition.SemVerAtLeast("version", "2.5.0")
               ]
            }
         ]
      };

      _store.SetAsync(_sampleDefinition).AsTask().GetAwaiter().GetResult();

      _store.SetAsync(new FlagDefinition
      {
         Key = "bench.ab3",
         Namespace = "prod",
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
      }).AsTask().GetAwaiter().GetResult();

      _store.SetAsync(FlagDefinition.CreateBoolean("bench.killed", true).WithKillSwitch(true, FlagValue.False)).AsTask().GetAwaiter().GetResult();

      _killedStore.SetAsync(FlagDefinition.CreateBoolean("bench.fast-bool", true)).AsTask().GetAwaiter().GetResult();
      _killedStore.SetGlobalKillSwitchAsync(true).AsTask().GetAwaiter().GetResult();

      _serializedDefinition = FlagJsonCodec.SerializeDefinition(_sampleDefinition, indented: false);
   }

   [Benchmark]
   public bool TypedBoolFastPath()
      => _flags.FastBool(_vipContext);

   [Benchmark]
   public decimal TypedDecimalClamped()
      => _flags.FeeRate(_vipContext);

   [Benchmark]
   public TimeSpan TypedTimeSpanClamped()
      => _flags.Timeout(_vipContext);

   [Benchmark]
   public BenchTier TypedEnumZeroReflection()
      => _flags.Tier(_vipContext);

   [Benchmark]
   public BenchRateLimit TypedJsonNativeAot()
      => _evaluator.EvaluateJson(BenchFlags.Keys.RateLimitJson, BenchJsonContext.Default.BenchRateLimit, DefaultRateLimit, _vipContext).Value;

   [Benchmark]
   public int BucketerMurmurFnv32()
      => MurmurFnvFlagBucketer.Shared.ComputeBucket("bench.rollout25", "user-42");

   [Benchmark]
   public bool Rollout25Percent()
      => _evaluator.EvaluateBool("bench.rollout25", false, _vipContext).Value;

   [Benchmark]
   public bool TargetingRuleMultiConditionSemVer()
      => _evaluator.EvaluateBool("bench.targeted", false, _vipContext).Value;

   [Benchmark]
   public string Multivariate3WaySplit()
      => _evaluator.EvaluateString("bench.ab3", "bm25", _vipContext).Value;

   [Benchmark]
   public bool KillSwitchPerFlag()
      => _evaluator.EvaluateBool("bench.killed", false, _vipContext).Value;

   [Benchmark]
   public bool KillSwitchGlobal()
      => _killedEvaluator.EvaluateBool("bench.fast-bool", false, _vipContext).Value;

   [Benchmark]
   public byte[] JsonCodecSerializeDefinition()
      => FlagJsonCodec.SerializeDefinition(_sampleDefinition, indented: false);

   [Benchmark]
   public bool JsonCodecDeserializeDefinition()
      => FlagJsonCodec.TryDeserializeDefinition(_serializedDefinition, out _);
}
