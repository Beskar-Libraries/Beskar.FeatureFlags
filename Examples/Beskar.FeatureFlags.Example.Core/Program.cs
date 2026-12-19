using System.Globalization;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.Example.Core;
using Beskar.FeatureFlags.Observability;
using Microsoft.Extensions.DependencyInjection;

Console.WriteLine("=== Beskar.FeatureFlags Core Example ===");
Console.WriteLine();

var tempDir = Path.Combine(Path.GetTempPath(), $"beskar-ff-ex-core-{Guid.NewGuid():N}");
var jsonFilePath = Path.Combine(tempDir, "flags.json");
const string envPrefix = "BESKAR_DEMO_FLAG_";

try
{
   Environment.SetEnvironmentVariable($"{envPrefix}COMMERCE__UPSTREAM_TIMEOUT", "00:00:12");

   var services = new ServiceCollection();

   services.AddBeskarFeatureFlags()
      .UseJsonFileStore(jsonFilePath, o => o.WatchForExternalChanges = false)
      .UseEnvironmentOverrides(envPrefix)
      .AddFlagSet<CommerceFlags>();

   await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

   var store = provider.GetRequiredService<IMutableFlagStore>();
   var evaluator = provider.GetRequiredService<IFlagEvaluator>();
   var flags = provider.GetRequiredService<CommerceFlags>();
   var stream = provider.GetRequiredService<IFlagChangeStream>();

   Console.WriteLine("[1] Seeding compile-time [FlagSet] catalog into single-binary JSON store...");
   await CommerceFlags.Catalog.SeedMissingDefaultsAsync(store);

   Console.WriteLine($"    Seeded {CommerceFlags.Catalog.Descriptors.Count} flags -> {jsonFilePath}");
   Console.WriteLine($"    MaxCartItems    : {flags.MaxCartItems()}");
   Console.WriteLine($"    PlatformFee     : {flags.PlatformFee().ToString(CultureInfo.InvariantCulture)} (Decimal)");
   Console.WriteLine($"    UpstreamTimeout : {flags.UpstreamTimeout()} (overridden by env var!)");
   Console.WriteLine($"    LegacyApiSunset : {flags.LegacyApiSunset():O}");
   Console.WriteLine($"    PricingTier     : {flags.PricingTier()}");

   var policyEval = evaluator.EvaluateJson(
      CommerceFlags.Keys.RateLimitPolicyJson,
      ExampleJsonContext.Default.RateLimitPolicy,
      new RateLimitPolicy(50, "fixed"));

   Console.WriteLine($"    RateLimitPolicy : {policyEval.Value.RequestsPerSecond} rps / {policyEval.Value.Algorithm} (NativeAOT JSON)");

   Console.WriteLine();
   Console.WriteLine("[2] Configuring 25% deterministic tenant rollout + EU SemVer VIP rule + 50/30/20 A/B experiment...");

   await store.SetAsync(
      new FlagDefinition
      {
         Key = CommerceFlags.Keys.IsExpressCheckoutEnabled,
         Namespace = "prod",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         KillSwitchValue = FlagValue.False,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.True,
         FallthroughRolloutBasisPoints = 2500,
         BucketAttribute = "tenantId",
         Rules =
         [
            new FlagRule
            {
               Id = "eu-enterprise-vip",
               ServeValue = FlagValue.True,
               VariantKey = "vip-eu",
               Conditions =
               [
                  FlagCondition.Equal("region", "eu-central"),
                  FlagCondition.SemVerAtLeast("version", "2.5.0")
               ]
            }
         ]
      },
      FlagMutationContext.By("marvin", "Start 25% canary + EU VIP access"));

   await store.SetAsync(
      new FlagDefinition
      {
         Key = CommerceFlags.Keys.SearchRankingModel,
         Namespace = "prod",
         ValueKind = FlagValueKind.String,
         Enabled = true,
         OffValue = "bm25",
         FallthroughValue = "bm25",
         FallthroughVariants =
         [
            new FlagVariantWeight { VariantKey = "control", Value = "bm25", WeightBasisPoints = 5000 },
            new FlagVariantWeight { VariantKey = "neural-v1", Value = "dense-v1", WeightBasisPoints = 3000 },
            new FlagVariantWeight { VariantKey = "hybrid-v2", Value = "hybrid-v2", WeightBasisPoints = 2000 }
         ]
      });

   var vipCtx = new FlagContext { UserId = "u-1", TenantId = "acme", Region = "eu-central", AppVersion = "2.8.0" };

   using (FlagAmbientContext.BeginScope(vipCtx))
   {
      var eval = flags.EvaluateIsExpressCheckoutEnabled();
      Console.WriteLine($"    Ambient VIP Eval : Value={eval.Value}, Reason={eval.Reason}, Rule={eval.RuleId}, Variant={eval.VariantKey}");
   }

   var hits = 0;

   for (var i = 0; i < 10_000; i++)
   {
      if (flags.IsExpressCheckoutEnabled(FlagContext.ForTenant($"tenant-{i}")))
      {
         hits++;
      }
   }

   Console.WriteLine(string.Create(
      CultureInfo.InvariantCulture,
      $"    25% Rollout (10,000 tenants): {hits} enabled ({hits / 100.0:F2}%)"));

   var variants = new Dictionary<string, int>(StringComparer.Ordinal);

   for (var i = 0; i < 10_000; i++)
   {
      var model = flags.SearchRankingModel(FlagContext.ForUser($"user-{i}"));
      variants[model] = variants.TryGetValue(model, out var c) ? c + 1 : 1;
   }

   Console.WriteLine(string.Create(
      CultureInfo.InvariantCulture,
      $"    50/30/20 A/B Split          : bm25={variants["bm25"] / 100.0:F1}%, dense-v1={variants["dense-v1"] / 100.0:F1}%, hybrid-v2={variants["hybrid-v2"] / 100.0:F1}%"));

   Console.WriteLine();
   Console.WriteLine("[3] Live change streaming + instant kill switch...");

   using var watchCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
   var killedReceived = new TaskCompletionSource<FlagChangeEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
   var hub = provider.GetRequiredService<FlagChangeHub>();

   var watchTask = Task.Run(async () =>
   {
      await foreach (var evt in stream.WatchAsync(CommerceFlags.Keys.IsExpressCheckoutEnabled, watchCts.Token))
      {
         if (evt.Kind == FlagChangeKind.KillSwitchToggled)
         {
            killedReceived.TrySetResult(evt);
            break;
         }
      }
   });

   while (hub.SubscriberCount == 0)
   {
      await Task.Yield();
   }

   await CommerceFlags.Ops.KillIsExpressCheckoutEnabledAsync(
      store,
      active: true,
      FlagMutationContext.By("oncall-sre", "Payment latency spike"));

   var killEvent = await killedReceived.Task;
   await watchTask;

   var afterKill = flags.EvaluateIsExpressCheckoutEnabled(vipCtx);
   Console.WriteLine($"    Stream event     : {killEvent.Kind} by {killEvent.Actor} ({killEvent.Reason})");
   Console.WriteLine($"    VIP after kill   : Value={afterKill.Value}, Reason={afterKill.Reason}, IsKillSwitch={afterKill.IsKillSwitch}");
}
finally
{
   Environment.SetEnvironmentVariable($"{envPrefix}COMMERCE__UPSTREAM_TIMEOUT", null);

   if (Directory.Exists(tempDir))
   {
      Directory.Delete(tempDir, recursive: true);
   }
}
