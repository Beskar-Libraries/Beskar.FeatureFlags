using System.Diagnostics.Metrics;
using Beskar.FeatureFlags.Bucketing;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Beskar.FeatureFlags.Tests.Fixtures;
using Beskar.FeatureFlags.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Tests;

public sealed class DependencyInjectionAndObservabilityTests
{
   [Test]
   public async Task CoreDependencyInjectionSupportsAllBuilderExtensionsWithScopeValidation()
   {
      var tempDir = Path.Combine(Path.GetTempPath(), $"beskar-ff-di-{Guid.NewGuid():N}");
      var jsonPath = Path.Combine(tempDir, "flags.json");
      var envPrefix = $"BESKAR_DI_{Guid.NewGuid():N}_";
      var envKey = envPrefix + "DI__ENABLED";

      try
      {
         Environment.SetEnvironmentVariable(envKey, "true");

         var clock = new ManualTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
         var observerInstance = new RecordingChangeObserver();
         var enricherInstance = new TestEnvironmentEnricher();
         var bucketerInstance = new ConstantBucketer { BucketValue = 2500 };

         var services = new ServiceCollection();

         services.AddBeskarFeatureFlags(o =>
            {
               o.BucketerAlgorithm = FlagRolloutAlgorithm.Fnv1a32;
               o.EnableMetrics = true;
            })
            .UseJsonFileStore(jsonPath, o =>
            {
               o.AutoCreateFile = true;
               o.WatchForExternalChanges = false;
            })
            .UseEnvironmentOverrides(envPrefix)
            .UseBucketer<Fnv1aFlagBucketer>()
            .UseBucketer(bucketerInstance)
            .UseTimeProvider(clock)
            .AddFlagSet<ManualDiFlagSet>()
            .AddContextEnricher<TestEnvironmentEnricher>()
            .AddContextEnricher(enricherInstance)
            .AddChangeObserver<RecordingChangeObserver>()
            .AddChangeObserver(observerInstance);

         await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         var flagSet = provider.GetRequiredService<ManualDiFlagSet>();
         var catalog = provider.GetRequiredService<IFlagCatalog>();
         var store = provider.GetRequiredService<IMutableFlagStore>();
         var effectiveStore = provider.GetRequiredService<IFlagStore>();
         var bucketer = provider.GetRequiredService<IFlagBucketer>();

         await Assert.That(catalog.Namespace).IsEqualTo("di");
         await Assert.That(bucketer).IsSameReferenceAs(bucketerInstance);
         await Assert.That(effectiveStore.Name).IsEqualTo("env+mutable");
         await Assert.That(flagSet.IsEnabled()).IsTrue();

         await catalog.SeedMissingDefaultsAsync(store);
         await Assert.That(store.TryGet("di.enabled", out _)).IsTrue();
         await Assert.That(observerInstance.Count).IsEqualTo(1);
         await Assert.That(File.Exists(jsonPath)).IsTrue();

         var noMetricsServices = new ServiceCollection();
         noMetricsServices.AddBeskarFeatureFlags(o =>
         {
            o.EnableMetrics = false;
            o.BucketerAlgorithm = FlagRolloutAlgorithm.Fnv1a32;
         });

         await using var noMetricsProvider = noMetricsServices.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         await Assert.That(noMetricsProvider.GetService<FlagMetrics>()).IsNull();
         await Assert.That(noMetricsProvider.GetRequiredService<IFlagBucketer>()).IsSameReferenceAs(Fnv1aFlagBucketer.Shared);
      }
      finally
      {
         Environment.SetEnvironmentVariable(envKey, null);

         if (Directory.Exists(tempDir))
         {
            Directory.Delete(tempDir, recursive: true);
         }
      }
   }

   [Test]
   public async Task FlagMetricsEmitsOpenTelemetryCountersAndSnapshotsAccurately()
   {
      using var metrics = new FlagMetrics();
      long evalCount = 0;
      long killCount = 0;
      long mutationCount = 0;

      using var listener = new MeterListener();
      listener.InstrumentPublished = (instrument, meterListener) =>
      {
         if (ReferenceEquals(instrument.Meter, metrics.Meter))
         {
            meterListener.EnableMeasurementEvents(instrument);
         }
      };

      listener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
      {
         switch (instrument.Name)
         {
            case "beskar.feature_flags.evaluations":
               Interlocked.Add(ref evalCount, measurement);
               break;

            case "beskar.feature_flags.kill_switch_hits":
               Interlocked.Add(ref killCount, measurement);
               break;

            case "beskar.feature_flags.mutations":
               Interlocked.Add(ref mutationCount, measurement);
               break;
         }
      });

      listener.Start();

      metrics.RecordEvaluation(FlagEvaluationReason.Fallthrough);
      metrics.RecordEvaluation(FlagEvaluationReason.RuleMatch);
      metrics.RecordEvaluation(FlagEvaluationReason.PercentageRollout);
      metrics.RecordEvaluation(FlagEvaluationReason.KillSwitch);
      metrics.RecordEvaluation(FlagEvaluationReason.GlobalKillSwitch);
      metrics.RecordEvaluation(FlagEvaluationReason.FlagNotFound);
      metrics.RecordMutation();
      metrics.RecordMutation();

      var snapshot = metrics.CaptureSnapshot();

      await Assert.That(snapshot.TotalEvaluations).IsEqualTo(6);
      await Assert.That(snapshot.RuleMatches).IsEqualTo(1);
      await Assert.That(snapshot.RolloutEvaluations).IsEqualTo(1);
      await Assert.That(snapshot.KillSwitchHits).IsEqualTo(2);
      await Assert.That(snapshot.MissingFlags).IsEqualTo(1);
      await Assert.That(snapshot.Mutations).IsEqualTo(2);

      await Assert.That(evalCount).IsEqualTo(6);
      await Assert.That(killCount).IsEqualTo(2);
      await Assert.That(mutationCount).IsEqualTo(2);
   }

   [Test]
   [Timeout(5000)]
   public async Task FlagChangeHubFiltersByKeyBroadcastsWildcardsAndCleansUpSubscribers(CancellationToken ct)
   {
      var hub = new FlagChangeHub();
      var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

      using var filteredCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
      using var allCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

      var filteredReceived = new List<FlagChangeEvent>();
      var allReceived = new List<FlagChangeEvent>();

      var filteredEnum = hub.WatchAsync("flag.a", filteredCts.Token).GetAsyncEnumerator(filteredCts.Token);
      var allEnum = hub.WatchAsync(null, allCts.Token).GetAsyncEnumerator(allCts.Token);

      var filteredNext = filteredEnum.MoveNextAsync().AsTask();
      var allNext = allEnum.MoveNextAsync().AsTask();

      await Assert.That(hub.SubscriberCount).IsEqualTo(2);

      var evB = new FlagChangeEvent
      {
         FlagKey = "flag.b",
         Kind = FlagChangeKind.Created,
         Version = 1,
         OccurredAtUtc = now,
         Actor = "a",
         Source = "local"
      };

      var evA = new FlagChangeEvent
      {
         FlagKey = "flag.a",
         Kind = FlagChangeKind.Updated,
         Version = 2,
         OccurredAtUtc = now,
         Actor = "a",
         Source = "local"
      };

      var evGlobal = new FlagChangeEvent
      {
         FlagKey = "*",
         Kind = FlagChangeKind.GlobalKillSwitchToggled,
         Version = 3,
         OccurredAtUtc = now,
         Actor = "a",
         Source = "local",
         GlobalKillSwitchActive = true
      };

      await hub.OnFlagChangedAsync(evB, ct);
      await hub.OnFlagChangedAsync(evA, ct);
      await hub.OnFlagChangedAsync(evGlobal, ct);

      await Assert.That(await filteredNext).IsTrue();
      filteredReceived.Add(filteredEnum.Current);

      await Assert.That(await filteredEnum.MoveNextAsync()).IsTrue();
      filteredReceived.Add(filteredEnum.Current);

      await Assert.That(await allNext).IsTrue();
      allReceived.Add(allEnum.Current);

      await Assert.That(await allEnum.MoveNextAsync()).IsTrue();
      allReceived.Add(allEnum.Current);

      await Assert.That(await allEnum.MoveNextAsync()).IsTrue();
      allReceived.Add(allEnum.Current);

      await filteredCts.CancelAsync();
      await allCts.CancelAsync();

      await filteredEnum.DisposeAsync();
      await allEnum.DisposeAsync();

      await Assert.That(filteredReceived.Select(static e => e.FlagKey).ToArray()).IsEquivalentTo(["flag.a", "*"]);
      await Assert.That(allReceived.Select(static e => e.FlagKey).ToArray()).IsEquivalentTo(["flag.b", "flag.a", "*"]);
      await Assert.That(hub.SubscriberCount).IsEqualTo(0);
   }

   [Test]
   public async Task EnvironmentVariableFlagStoreParsesAllTypesAndGlobalKillSwitch()
   {
      var prefix = $"BESKAR_ENV_{Guid.NewGuid():N}_";
      var vars = new Dictionary<string, string>
      {
         [prefix + "BOOL__TRUE"] = "true",
         [prefix + "BOOL__FALSE"] = "false",
         [prefix + "JSON__OBJ"] = """{"k":1}""",
         [prefix + "JSON__ARR"] = "[1,2,3]",
         [prefix + "NUM__INT"] = "42",
         [prefix + "NUM__LONG"] = "5000000000",
         [prefix + "NUM__DEC"] = "19.95",
         [prefix + "NUM__DBL"] = "1.5e10",
         [prefix + "TIME__DTO"] = "2026-07-04T10:20:30+00:00",
         [prefix + "TIME__SPAN"] = "00:02:30",
         [prefix + "TEXT__RAW_NAME"] = "hello-world",
         [prefix + "GLOBAL_KILL_SWITCH"] = "1"
      };

      try
      {
         foreach (var pair in vars)
         {
            Environment.SetEnvironmentVariable(pair.Key, pair.Value);
         }

         var clock = new ManualTimeProvider(new DateTimeOffset(2026, 7, 4, 0, 0, 0, TimeSpan.Zero));
         var store = new EnvironmentVariableFlagStore(prefix, clock);
         var snapshot = store.GetSnapshot();

         await Assert.That(store.Name).IsEqualTo($"env:{prefix}");
         await Assert.That(snapshot.GlobalKillSwitchActive).IsTrue();

         await Assert.That(store.TryGet("bool.true", out var bTrue)).IsTrue();
         await Assert.That(bTrue!.Enabled).IsTrue();

         await Assert.That(store.TryGet("bool.false", out var bFalse)).IsTrue();
         await Assert.That(bFalse!.Enabled).IsFalse();

         await Assert.That(store.TryGet("json.obj", out var jObj)).IsTrue();
         await Assert.That(jObj!.FallthroughValue.Kind).IsEqualTo(FlagValueKind.Json);

         await Assert.That(store.TryGet("json.arr", out var jArr)).IsTrue();
         await Assert.That(jArr!.FallthroughValue.Kind).IsEqualTo(FlagValueKind.Json);

         await Assert.That(store.TryGet("num.int", out var nInt)).IsTrue();
         await Assert.That(nInt!.FallthroughValue.Kind).IsEqualTo(FlagValueKind.Int32);
         await Assert.That(nInt.FallthroughValue.TryGetInt32(out var iv) && iv == 42).IsTrue();

         await Assert.That(store.TryGet("num.long", out var nLong)).IsTrue();
         await Assert.That(nLong!.FallthroughValue.Kind).IsEqualTo(FlagValueKind.Int64);
         await Assert.That(nLong.FallthroughValue.TryGetInt64(out var lv) && lv == 5_000_000_000L).IsTrue();

         await Assert.That(store.TryGet("num.dec", out var nDec)).IsTrue();
         await Assert.That(nDec!.FallthroughValue.Kind).IsEqualTo(FlagValueKind.Decimal);
         await Assert.That(nDec.FallthroughValue.TryGetDecimal(out var decv) && decv == 19.95m).IsTrue();

         await Assert.That(store.TryGet("num.dbl", out var nDbl)).IsTrue();
         await Assert.That(nDbl!.FallthroughValue.Kind).IsEqualTo(FlagValueKind.Double);
         await Assert.That(nDbl.FallthroughValue.TryGetDouble(out var dblv) && Math.Abs(dblv - 1.5e10) < 1.0).IsTrue();

         await Assert.That(store.TryGet("time.dto", out var tDto)).IsTrue();
         await Assert.That(tDto!.FallthroughValue.Kind).IsEqualTo(FlagValueKind.DateTimeOffset);

         await Assert.That(store.TryGet("time.span", out var tSpan)).IsTrue();
         await Assert.That(tSpan!.FallthroughValue.Kind).IsEqualTo(FlagValueKind.TimeSpan);
         await Assert.That(tSpan.FallthroughValue.TryGetTimeSpan(out var tsv) && tsv == TimeSpan.FromSeconds(150)).IsTrue();

         await Assert.That(store.TryGet("text.raw-name", out var txt)).IsTrue();
         await Assert.That(txt!.FallthroughValue.Kind).IsEqualTo(FlagValueKind.String);
         await Assert.That(txt.FallthroughValue.TryGetString(out var sv) && sv == "hello-world").IsTrue();

         Environment.SetEnvironmentVariable(prefix + "GLOBAL_KILL_SWITCH", "false");
         store.Reload();
         await Assert.That(store.GetSnapshot().GlobalKillSwitchActive).IsFalse();
      }
      finally
      {
         foreach (var key in vars.Keys)
         {
            Environment.SetEnvironmentVariable(key, null);
         }
      }
   }

   [Test]
   public async Task CompositeAndJsonFileStoresHandleFullLifecycleAndCorruptRecovery()
   {
      await Assert.That(() => new CompositeFlagStore([])).Throws<ArgumentException>();

      var upper = new InMemoryFlagStore(name: "upper");
      var lower = new InMemoryFlagStore(name: "lower");
      var composite = new CompositeFlagStore([upper, lower], name: "layered");

      await lower.SetAsync(FlagDefinition.CreateBoolean("f.a", false));
      var snap1 = composite.GetSnapshot();
      var snap2 = composite.GetSnapshot();

      await Assert.That(ReferenceEquals(snap1, snap2)).IsTrue();
      await Assert.That(composite.TryGet("f.a", out var fromLower) && !fromLower!.Enabled).IsTrue();

      await upper.SetAsync(FlagDefinition.CreateBoolean("f.a", true));
      var snap3 = composite.GetSnapshot();

      await Assert.That(ReferenceEquals(snap2, snap3)).IsFalse();
      await Assert.That(composite.TryGet("f.a", out var fromUpper) && fromUpper!.Enabled).IsTrue();

      await lower.SetGlobalKillSwitchAsync(true);
      await Assert.That(composite.GetSnapshot().GlobalKillSwitchActive).IsTrue();

      var tempDir = Path.Combine(Path.GetTempPath(), $"beskar-ff-json-life-{Guid.NewGuid():N}");
      var filePath = Path.Combine(tempDir, "nested", "flags.json");

      try
      {
         using var store = new JsonFileFlagStore(new JsonFileFlagStoreOptions
         {
            FilePath = filePath,
            AutoCreateFile = false,
            WatchForExternalChanges = false
         });

         await Assert.That(File.Exists(filePath)).IsFalse();
         await Assert.That(await store.ReloadFromDiskAsync()).IsFalse();

         var observer = new RecordingChangeObserver();
         store.AddObserver(observer);

         await store.SetAsync(FlagDefinition.CreateBoolean("f.live", true));
         await Assert.That(File.Exists(filePath)).IsTrue();
         await Assert.That(store.FilePath).IsEqualTo(Path.GetFullPath(filePath));
         await Assert.That(observer.Count).IsEqualTo(1);

         await Assert.That(await store.SetKillSwitchAsync("f.missing", true)).IsNull();
         await Assert.That(await store.SetKillSwitchAsync("f.live", true)).IsNotNull();

         await Assert.That(await store.SetPercentageRolloutAsync("f.missing", 50.0)).IsNull();
         await Assert.That(await store.SetPercentageRolloutAsync("f.live", 50.0)).IsNotNull();

         await store.SetGlobalKillSwitchAsync(true);
         await store.ReplaceAllAsync([FlagDefinition.CreateBoolean("f.replaced", true)], globalKillSwitchActive: false);

         await Assert.That(await store.RemoveAsync("f.missing")).IsFalse();
         await Assert.That(await store.RemoveAsync("f.replaced")).IsTrue();

         store.RemoveObserver(observer);
         var countAfterRemove = observer.Count;
         await store.SetAsync(FlagDefinition.CreateBoolean("f.unobserved", true));
         await Assert.That(observer.Count).IsEqualTo(countAfterRemove);

         await File.WriteAllTextAsync(filePath, string.Empty);
         await Assert.That(await store.ReloadFromDiskAsync()).IsFalse();

         await File.WriteAllTextAsync(filePath, "{corrupt json");
         await Assert.That(await store.ReloadFromDiskAsync()).IsFalse();

         await store.SetAsync(FlagDefinition.CreateBoolean("f.valid", true));
         await Assert.That(await store.ReloadFromDiskAsync()).IsTrue();
         await Assert.That(store.TryGet("f.valid", out _)).IsTrue();

         store.Dispose();
         store.Dispose();
      }
      finally
      {
         if (Directory.Exists(tempDir))
         {
            Directory.Delete(tempDir, recursive: true);
         }
      }
   }

   [Test]
   public async Task EnvironmentOverridesRemainActiveWhenJsonFileStoreIsConfiguredAfterwards()
   {
      var tempDir = Path.Combine(Path.GetTempPath(), $"beskar-ff-env-order-{Guid.NewGuid():N}");
      var filePath = Path.Combine(tempDir, "flags.json");
      var envPrefix = $"BESKAR_ORDER_{Guid.NewGuid():N}_";

      try
      {
         Environment.SetEnvironmentVariable($"{envPrefix}CHECKOUT__ENABLED", "false");
         Environment.SetEnvironmentVariable($"{envPrefix}GLOBAL_KILL_SWITCH", "true");

         var services = new ServiceCollection();
         services.AddBeskarFeatureFlags()
            .UseEnvironmentOverrides(envPrefix)
            .UseJsonFileStore(filePath, o => o.WatchForExternalChanges = false);

         await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         var store = provider.GetRequiredService<IMutableFlagStore>();
         var evaluator = provider.GetRequiredService<IFlagEvaluator>();

         await store.SetAsync(FlagDefinition.CreateBoolean("checkout.enabled", true));

         await Assert.That(evaluator.IsGlobalKillSwitchActive).IsTrue();
         await Assert.That(evaluator.EvaluateBool("checkout.enabled").Value).IsFalse();
      }
      finally
      {
         Environment.SetEnvironmentVariable($"{envPrefix}CHECKOUT__ENABLED", null);
         Environment.SetEnvironmentVariable($"{envPrefix}GLOBAL_KILL_SWITCH", null);

         if (Directory.Exists(tempDir))
         {
            Directory.Delete(tempDir, recursive: true);
         }
      }
   }

   [Test]
   [Timeout(5000)]
   public async Task RepeatedAddBeskarFeatureFlagsCallsDoNotDuplicateStreamEvents(CancellationToken ct)
   {
      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags();
      services.AddBeskarFeatureFlags();

      await using var provider = services.BuildServiceProvider(
         new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var stream = provider.GetRequiredService<IFlagChangeStream>();
      var hub = provider.GetRequiredService<FlagChangeHub>();

      var enumerator = stream.WatchAsync(null, ct).GetAsyncEnumerator(ct);
      var firstMove = enumerator.MoveNextAsync().AsTask();

      while (hub.SubscriberCount == 0)
      {
         await Task.Yield();
      }

      await store.SetAsync(FlagDefinition.CreateBoolean("mod.first", true), ct: ct);
      await store.SetAsync(FlagDefinition.CreateBoolean("mod.second", true), ct: ct);

      await Assert.That(await firstMove).IsTrue();
      var firstEvent = enumerator.Current;

      await Assert.That(await enumerator.MoveNextAsync()).IsTrue();
      var secondEvent = enumerator.Current;

      await enumerator.DisposeAsync();

      await Assert.That(firstEvent.FlagKey).IsEqualTo("mod.first");
      await Assert.That(secondEvent.FlagKey).IsEqualTo("mod.second");
   }
}
