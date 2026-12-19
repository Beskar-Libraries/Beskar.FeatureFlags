using System.Text;
using Beskar.FeatureFlags.Bucketing;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Serialization;
using Beskar.FeatureFlags.Stores;
using Beskar.FeatureFlags.Tests.Fixtures;
using Beskar.FeatureFlags.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Tests;

public sealed class StoresAndCodecEdgeCaseTests
{
   [Test]
   public async Task JsonCodecRoundTripsComplexDefinitionAndSnapshotDocument()
   {
      var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
      var end = new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero);

      var complex = new FlagDefinition
      {
         Key = "complex.flag",
         Namespace = "billing",
         ValueKind = FlagValueKind.Decimal,
         Enabled = true,
         KillSwitchActive = true,
         KillSwitchValue = FlagValue.FromDecimal(0.01m),
         OffValue = FlagValue.FromDecimal(0.02m),
         FallthroughValue = FlagValue.FromDecimal(0.05m),
         FallthroughVariantKey = "standard",
         FallthroughRolloutBasisPoints = 4500,
         FallthroughVariants =
         [
            new FlagVariantWeight { VariantKey = "v1", Value = FlagValue.FromDecimal(0.03m), WeightBasisPoints = 5000 },
            new FlagVariantWeight { VariantKey = "v2", Value = FlagValue.FromDecimal(0.04m), WeightBasisPoints = 5000 }
         ],
         BucketAttribute = "tenantId",
         BucketingSalt = "custom-salt-2026",
         Rules =
         [
            new FlagRule
            {
               Id = "vip-rule",
               Description = "VIP tenants",
               ServeValue = FlagValue.FromDecimal(0.015m),
               VariantKey = "vip",
               RolloutBasisPoints = 8000,
               BucketAttribute = "userId",
               Conditions =
               [
                  FlagCondition.InSet("tenantId", ["acme", "stark"], caseSensitive: true),
                  FlagCondition.SemVerAtLeast("version", "2.0.0")
               ]
            }
         ],
         Prerequisites =
         [
            new FlagPrerequisite { FlagKey = "core.billing", ExpectedValue = FlagValue.True }
         ],
         Schedule = new FlagScheduleWindow(start, end),
         Description = "Complex decimal flag",
         Tags = ["billing", "tier-1"],
         Version = 7,
         UpdatedAtUtc = start,
         UpdatedBy = "marvin"
      };

      var store = new InMemoryFlagStore();
      await store.SetAsync(complex);
      await store.SetGlobalKillSwitchAsync(true);

      var snapBytes = FlagJsonCodec.SerializeSnapshot(store.GetSnapshot(), indented: true);
      var parsed = FlagJsonCodec.TryDeserializeSnapshotDocument(snapBytes, out var globalKill, out var defs);

      await Assert.That(parsed).IsTrue();
      await Assert.That(globalKill).IsTrue();
      await Assert.That(defs.Count).IsEqualTo(1);

      var restored = defs[0];
      await Assert.That(restored.Key).IsEqualTo("complex.flag");
      await Assert.That(restored.Namespace).IsEqualTo("billing");
      await Assert.That(restored.BucketingSalt).IsEqualTo("custom-salt-2026");
      await Assert.That(restored.KillSwitchActive).IsTrue();
      await Assert.That(restored.KillSwitchValue).IsEqualTo(FlagValue.FromDecimal(0.01m));
      await Assert.That(restored.FallthroughVariants!.Count).IsEqualTo(2);
      await Assert.That(restored.Rules.Count).IsEqualTo(1);
      await Assert.That(restored.Rules[0].Conditions[0].CaseSensitive).IsTrue();
      await Assert.That(restored.Rules[0].Conditions[0].Values!.Count).IsEqualTo(2);
      await Assert.That(restored.Prerequisites.Count).IsEqualTo(1);
      await Assert.That(restored.Schedule).IsEqualTo(new FlagScheduleWindow(start, end));
      await Assert.That(restored.Tags.Count).IsEqualTo(2);
      await Assert.That(restored.Version).IsEqualTo(7);

      await Assert.That(FlagJsonCodec.TryDeserializeSnapshotDocument(Encoding.UTF8.GetBytes("[]"), out _, out _)).IsFalse();
      await Assert.That(FlagJsonCodec.TryDeserializeSnapshotDocument([], out _, out _)).IsFalse();
   }

   [Test]
   public async Task InMemoryStoreHandlesMissingKeysObserverRemovalAndConcurrentAccess()
   {
      var observer = new RecordingChangeObserver();
      var store = new InMemoryFlagStore(observers: [observer]);

      await Assert.That(await store.RemoveAsync("does.not.exist")).IsFalse();
      await Assert.That(await store.SetKillSwitchAsync("does.not.exist", true)).IsNull();
      await Assert.That(await store.SetPercentageRolloutAsync("does.not.exist", 50d)).IsNull();

      await store.SetAsync(FlagDefinition.CreateBoolean("f.1", true));
      await Assert.That(observer.Count).IsEqualTo(1);

      store.RemoveObserver(observer);
      await store.SetAsync(FlagDefinition.CreateBoolean("f.2", true));
      await Assert.That(observer.Count).IsEqualTo(1);

      var evaluator = new FlagEvaluator(store);
      var tasks = new List<Task>();

      for (var w = 0; w < 4; w++)
      {
         var workerId = w;
         tasks.Add(Task.Run(async () =>
         {
            for (var i = 0; i < 50; i++)
            {
               await store.SetAsync(FlagDefinition.CreateBoolean($"concurrent.{workerId}", (i & 1) == 0));
               _ = evaluator.EvaluateBool($"concurrent.{workerId}");
            }
         }));
      }

      await Task.WhenAll(tasks);
      await Assert.That(store.GetSnapshot().Count).IsGreaterThanOrEqualTo(6);
   }

   [Test]
   [Timeout(8000)]
   public async Task JsonFileStoreHotReloadsViaFileSystemWatcherAndHandlesMissingOrCorruptFiles(CancellationToken ct)
   {
      var tempDir = Path.Combine(Path.GetTempPath(), $"beskar-ff-watch-{Guid.NewGuid():N}");
      var filePath = Path.Combine(tempDir, "watched.json");

      try
      {
         var hub = new FlagChangeHub();

         using var store = new JsonFileFlagStore(
            new JsonFileFlagStoreOptions { FilePath = filePath, WatchForExternalChanges = true, DebounceMilliseconds = 25 },
            observers: [hub]);

         await store.SetAsync(FlagDefinition.CreateValue("live.count", FlagValue.FromInt32(10)), ct: ct);
         await store.SetPercentageRolloutAsync("live.count", 50d, ct: ct);
         await store.SetKillSwitchAsync("live.count", true, FlagValue.FromInt32(0), ct: ct);
         await store.SetGlobalKillSwitchAsync(false, ct: ct);

         var reloadedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
         var readyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

         var watchTask = Task.Run(async () =>
         {
            readyTcs.TrySetResult();

            await foreach (var evt in hub.WatchAsync(null, ct))
            {
               if (evt.Kind == FlagChangeKind.Reloaded
                  && store.TryGet("live.count", out var def)
                  && def is not null
                  && def.FallthroughValue.TryGetInt32(out var val)
                  && val == 777)
               {
                  reloadedTcs.TrySetResult();
                  break;
               }
            }
         }, ct);

         await readyTcs.Task;

         while (hub.SubscriberCount == 0)
         {
            await Task.Yield();
         }

         var externalStore = new InMemoryFlagStore();
         await externalStore.SetAsync(FlagDefinition.CreateValue("live.count", FlagValue.FromInt32(777)), ct: ct);
         var bytes = FlagJsonCodec.SerializeSnapshot(externalStore.GetSnapshot(), indented: true);
         await File.WriteAllBytesAsync(filePath, bytes, ct);

         await reloadedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
         await watchTask;

         await Assert.That(new FlagEvaluator(store).EvaluateInt32("live.count").Value).IsEqualTo(777);

         await File.WriteAllTextAsync(filePath, "{corrupt-json", ct);
         await Assert.That(await store.ReloadFromDiskAsync(ct)).IsFalse();

         await Assert.That(await store.RemoveAsync("live.count", ct: ct)).IsTrue();
         await Assert.That(await store.RemoveAsync("live.count", ct: ct)).IsFalse();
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
   public async Task CompositeStoreEnvGlobalKillAndBuilderExtensionsWireAllOptions()
   {
      await Assert.That(() => new CompositeFlagStore([])).Throws<ArgumentException>();

      var top = new InMemoryFlagStore(name: "top");
      var mid = new InMemoryFlagStore(name: "mid");
      var bot = new InMemoryFlagStore(name: "bot");

      await bot.SetAsync(FlagDefinition.CreateValue("k.1", FlagValue.FromInt32(1)));
      await mid.SetAsync(FlagDefinition.CreateValue("k.1", FlagValue.FromInt32(2)));
      await bot.SetAsync(FlagDefinition.CreateValue("k.2", FlagValue.FromInt32(20)));

      var composite = new CompositeFlagStore([top, mid, bot]);
      await Assert.That(composite.TryGet("k.1", out var k1) && k1!.FallthroughValue.TryGetInt32(out var v1) && v1 == 2).IsTrue();
      await Assert.That(composite.TryGet("k.2", out var k2) && k2!.FallthroughValue.TryGetInt32(out var v2) && v2 == 20).IsTrue();
      await Assert.That(composite.TryGet("k.missing", out _)).IsFalse();

      await top.SetAsync(FlagDefinition.CreateValue("k.1", FlagValue.FromInt32(99)));
      await Assert.That(composite.TryGet("k.1", out var k1Top) && k1Top!.FallthroughValue.TryGetInt32(out var vTop) && vTop == 99).IsTrue();

      var envPrefix = $"BESKAR_KILL_TEST_{Guid.NewGuid():N}_";
      var clock = new ManualTimeProvider(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
      var observerInstance = new RecordingChangeObserver();

      try
      {
         Environment.SetEnvironmentVariable($"{envPrefix}GLOBAL_KILL_SWITCH", "true");
         var envStore = new EnvironmentVariableFlagStore(envPrefix, clock);

         await Assert.That(envStore.GetSnapshot().GlobalKillSwitchActive).IsTrue();

         Environment.SetEnvironmentVariable($"{envPrefix}GLOBAL_KILL_SWITCH", "false");
         envStore.Reload();
         await Assert.That(envStore.GetSnapshot().GlobalKillSwitchActive).IsFalse();

         var services = new ServiceCollection();
         services.AddBeskarFeatureFlags(o => o.BucketerAlgorithm = FlagRolloutAlgorithm.Fnv1a32)
            .UseTimeProvider(clock)
            .UseBucketer<ConstantBucketer>()
            .UseBucketer(Fnv1aFlagBucketer.Shared)
            .AddContextEnricher<TestEnvironmentEnricher>()
            .AddContextEnricher(new TestEnvironmentEnricher())
            .AddChangeObserver<RecordingChangeObserver>()
            .AddChangeObserver(observerInstance);

         await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         var store = provider.GetRequiredService<IMutableFlagStore>();
         await store.SetAsync(FlagDefinition.CreateBoolean("di.test", true));

         await Assert.That(observerInstance.Count).IsEqualTo(1);
         await Assert.That(provider.GetRequiredService<IFlagBucketer>()).IsSameReferenceAs(Fnv1aFlagBucketer.Shared);
      }
      finally
      {
         Environment.SetEnvironmentVariable($"{envPrefix}GLOBAL_KILL_SWITCH", null);
      }
   }

   [Test]
   public async Task JsonCodecRejectsMismatchedTokenTypesWithoutThrowing()
   {
      var nonStringKey = Encoding.UTF8.GetBytes("""{"key":123,"enabled":true}""");
      var fractionalVersion = Encoding.UTF8.GetBytes("""{"key":"demo.flag","version":1.5}""");
      var badSnapshot = Encoding.UTF8.GetBytes("""{"globalKillSwitch":false,"flags":[{"key":123}]}""");

      await Assert.That(FlagJsonCodec.TryDeserializeDefinition(nonStringKey, out var parsedKey)).IsFalse();
      await Assert.That(parsedKey).IsNull();

      await Assert.That(FlagJsonCodec.TryDeserializeDefinition(fractionalVersion, out var parsedVer)).IsFalse();
      await Assert.That(parsedVer).IsNull();

      await Assert.That(FlagJsonCodec.TryDeserializeSnapshotDocument(badSnapshot, out _, out _)).IsFalse();
   }

   [Test]
   public async Task JsonCodecIgnoresMismatchedContainerValuesWithoutCorruptingSiblingFields()
   {
      var payload = Encoding.UTF8.GetBytes("""
         {
            "key": "safety.gate",
            "namespace": "prod",
            "valueKind": "Boolean",
            "enabled": true,
            "tags": { "enabled": false },
            "killSwitchActive": true
         }
         """);

      var ok = FlagJsonCodec.TryDeserializeDefinition(payload, out var def);

      await Assert.That(ok).IsTrue();
      await Assert.That(def).IsNotNull();
      await Assert.That(def!.Enabled).IsTrue();
      await Assert.That(def.KillSwitchActive).IsTrue();
   }

   [Test]
   public async Task JsonCodecPreservesShorthandValueKindRegardlessOfPropertyOrder()
   {
      var reorderedJson = Encoding.UTF8.GetBytes("""
         {
            "key": "pricing.fee",
            "fallthroughValue": 12.75,
            "valueKind": "Decimal",
            "enabled": true
         }
         """);

      var ok = FlagJsonCodec.TryDeserializeDefinition(reorderedJson, out var def);

      await Assert.That(ok).IsTrue();
      await Assert.That(def).IsNotNull();
      await Assert.That(def!.FallthroughValue).IsEqualTo(FlagValue.FromDecimal(12.75m));
   }

   [Test]
   public async Task JsonFileStorePersistsMutationToDiskEvenWhenObserverThrows()
   {
      var tempDir = Path.Combine(Path.GetTempPath(), $"beskar-ff-throw-{Guid.NewGuid():N}");
      var filePath = Path.Combine(tempDir, "flags.json");

      try
      {
         var failingObserver = new ThrowingChangeObserver { ShouldThrow = true };

         using var store = new JsonFileFlagStore(
            new JsonFileFlagStoreOptions { FilePath = filePath, WatchForExternalChanges = false },
            observers: [failingObserver]);

         await Assert.That(async () => await store.SetAsync(FlagDefinition.CreateBoolean("durable.flag", true)))
            .Throws<InvalidOperationException>();

         using var reopened = new JsonFileFlagStore(
            new JsonFileFlagStoreOptions { FilePath = filePath, WatchForExternalChanges = false });

         var existsInMemory = store.TryGet("durable.flag", out _);
         var existsOnDisk = reopened.TryGet("durable.flag", out _);

         await Assert.That(existsOnDisk).IsEqualTo(existsInMemory);
      }
      finally
      {
         if (Directory.Exists(tempDir))
         {
            Directory.Delete(tempDir, recursive: true);
         }
      }
   }
}
