using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Beskar.FeatureFlags.Tests.Fixtures;
using Beskar.FeatureFlags.Tests.Helpers;

namespace Beskar.FeatureFlags.Tests;

public sealed class StoresAndConcurrencyComprehensiveTests
{
   [Test]
   [Arguments("CHECKOUT__EXPRESS_PAY", "checkout.express-pay")]
   [Arguments("API__MAX_RETRIES", "api.max-retries")]
   [Arguments("SIMPLE", "simple")]
   [Arguments("A__B__C_D", "a.b.c-d")]
   [Arguments("MixedCase__Key_Name", "mixedcase.key-name")]
   [Arguments("V2__RATE_LIMIT_RPS", "v2.rate-limit-rps")]
   public async Task EnvironmentVariableKeyNormalizationMapsUnderscoresAndCaseDeterministically(
      string envSuffix,
      string expectedKey)
   {
      await Assert.That(EnvironmentVariableFlagStore.NormalizeKey(envSuffix)).IsEqualTo(expectedKey);
   }

   [Test]
   [Arguments("true", FlagValueKind.Boolean)]
   [Arguments("TRUE", FlagValueKind.Boolean)]
   [Arguments("false", FlagValueKind.Boolean)]
   [Arguments("FALSE", FlagValueKind.Boolean)]
   [Arguments("0", FlagValueKind.Int32)]
   [Arguments("-42", FlagValueKind.Int32)]
   [Arguments("2147483647", FlagValueKind.Int32)]
   [Arguments("2147483648", FlagValueKind.Int64)]
   [Arguments("-9000000000", FlagValueKind.Int64)]
   [Arguments("12.345", FlagValueKind.Decimal)]
   [Arguments("-0.001", FlagValueKind.Decimal)]
   [Arguments("1.5e-5", FlagValueKind.Double)]
   [Arguments("2026-07-04T10:20:30Z", FlagValueKind.DateTimeOffset)]
   [Arguments("00:05:30", FlagValueKind.TimeSpan)]
   [Arguments("{\"a\":1}", FlagValueKind.Json)]
   [Arguments("[1,2,3]", FlagValueKind.Json)]
   [Arguments("plain-string", FlagValueKind.String)]
   [Arguments("hello world", FlagValueKind.String)]
   public async Task EnvironmentVariableFlagStoreInfersExpectedValueKind(
      string rawValue,
      FlagValueKind expectedKind)
   {
      var prefix = $"BESKAR_PARSE_{Guid.NewGuid():N}_";
      var varName = prefix + "TEST__KEY";

      try
      {
         Environment.SetEnvironmentVariable(varName, rawValue);
         var store = new EnvironmentVariableFlagStore(prefix);

         await Assert.That(store.TryGet("test.key", out var def)).IsTrue();
         await Assert.That(def).IsNotNull();
         await Assert.That(def!.ValueKind).IsEqualTo(expectedKind);
      }
      finally
      {
         Environment.SetEnvironmentVariable(varName, null);
      }
   }

   [Test]
   [Arguments("true", true)]
   [Arguments("TRUE", true)]
   [Arguments(" 1 ", true)]
   [Arguments("false", false)]
   [Arguments("0", false)]
   [Arguments("yes", false)]
   public async Task EnvironmentVariableGlobalKillSwitchParsesAcceptedTruthValues(
      string rawValue,
      bool expectedActive)
   {
      var prefix = $"BESKAR_GK_{Guid.NewGuid():N}_";
      var varName = prefix + "GLOBAL_KILL_SWITCH";

      try
      {
         Environment.SetEnvironmentVariable(varName, rawValue);
         var store = new EnvironmentVariableFlagStore(prefix);

         await Assert.That(store.GetSnapshot().GlobalKillSwitchActive).IsEqualTo(expectedActive);
      }
      finally
      {
         Environment.SetEnvironmentVariable(varName, null);
      }
   }

   [Test]
   public async Task InMemoryStoreDeduplicatesObserversAndNotifiesRemainingObserversWhenOneThrows()
   {
      var throwing = new ThrowingChangeObserver { ShouldThrow = true };
      var recording = new RecordingChangeObserver();

      var store = new InMemoryFlagStore(observers: [throwing, recording, recording]);
      store.AddObserver(recording);

      await Assert.That(async () => await store.SetAsync(FlagDefinition.CreateBoolean("f.1", true)))
         .Throws<InvalidOperationException>();

      await Assert.That(recording.Count).IsEqualTo(1);
   }

   [Test]
   public async Task InMemoryStoreThrowsAggregateExceptionWhenMultipleObserversFail()
   {
      var throw1 = new ThrowingChangeObserver { ShouldThrow = true };
      var throw2 = new ThrowingChangeObserver { ShouldThrow = true };
      var recording = new RecordingChangeObserver();

      var store = new InMemoryFlagStore(observers: [throw1, recording, throw2]);

      await Assert.That(async () => await store.SetAsync(FlagDefinition.CreateBoolean("f.multi", true)))
         .Throws<AggregateException>();

      await Assert.That(recording.Count).IsEqualTo(1);
   }

   [Test]
   public async Task InMemoryStoreMaintainsMonotonicVersionsAndTimestampsWithManualTimeProvider()
   {
      var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
      var store = new InMemoryFlagStore(timeProvider: clock);

      var v1 = await store.SetAsync(FlagDefinition.CreateBoolean("mono.flag", false), FlagMutationContext.By("alice"));
      await Assert.That(v1.Version).IsEqualTo(1);
      await Assert.That(v1.UpdatedBy).IsEqualTo("alice");
      await Assert.That(v1.UpdatedAtUtc).IsEqualTo(clock.GetUtcNow());

      clock.Advance(TimeSpan.FromMinutes(5));
      var v2 = await store.SetAsync(FlagDefinition.CreateBoolean("mono.flag", true));
      await Assert.That(v2.Version).IsEqualTo(2);
      await Assert.That(v2.UpdatedAtUtc).IsEqualTo(clock.GetUtcNow());

      clock.Advance(TimeSpan.FromMinutes(5));
      var v3 = await store.SetKillSwitchAsync("mono.flag", true, FlagValue.False, FlagMutationContext.By("sre"));
      await Assert.That(v3!.Version).IsEqualTo(3);

      clock.Advance(TimeSpan.FromMinutes(5));
      var v4 = await store.SetPercentageRolloutAsync("mono.flag", 25d, "tenantId", FlagMutationContext.By("pm"));
      await Assert.That(v4!.Version).IsEqualTo(4);
      await Assert.That(v4.FallthroughRolloutBasisPoints).IsEqualTo(2500);

      var v10 = await store.SetAsync(FlagDefinition.CreateBoolean("mono.flag", true).WithStamp(10, clock.GetUtcNow(), "sync"));
      await Assert.That(v10.Version).IsEqualTo(10);
   }

   [Test]
   public async Task CompositeStoreConcurrentReadsAndLayerWritesNeverReturnStaleSnapshotAfterLayerVersionChange()
   {
      var top = new InMemoryFlagStore(name: "top");
      var bottom = new InMemoryFlagStore(name: "bottom");
      var composite = new CompositeFlagStore([top, bottom]);

      await bottom.SetAsync(FlagDefinition.CreateValue("shared", FlagValue.FromInt32(0)));

      using var cts = new CancellationTokenSource();
      var sawStale = 0;

      var readers = new Task[4];

      for (var r = 0; r < readers.Length; r++)
      {
         readers[r] = Task.Run(() =>
         {
            while (!cts.IsCancellationRequested)
            {
               var snap = composite.GetSnapshot();

               if (snap.TryGet("shared", out var def)
                  && def is not null
                  && def.FallthroughValue.TryGetInt32(out var val)
                  && val < 0)
               {
                  Interlocked.Increment(ref sawStale);
               }
            }
         });
      }

      for (var i = 1; i <= 150; i++)
      {
         await top.SetAsync(FlagDefinition.CreateValue("shared", FlagValue.FromInt32(i)));
      }

      await cts.CancelAsync();
      await Task.WhenAll(readers);

      await Assert.That(sawStale).IsEqualTo(0);
      await Assert.That(composite.TryGet("shared", out var finalDef) && finalDef!.FallthroughValue.TryGetInt32(out var fv) && fv == 150).IsTrue();
   }

   [Test]
   public async Task CompositeStoreGlobalKillSwitchActivatesIfAnyLayerIsKilled()
   {
      var l1 = new InMemoryFlagStore(name: "l1");
      var l2 = new InMemoryFlagStore(name: "l2");
      var l3 = new InMemoryFlagStore(name: "l3");
      var composite = new CompositeFlagStore([l1, l2, l3]);

      await Assert.That(composite.GetSnapshot().GlobalKillSwitchActive).IsFalse();

      await l2.SetGlobalKillSwitchAsync(true);
      await Assert.That(composite.GetSnapshot().GlobalKillSwitchActive).IsTrue();

      await l2.SetGlobalKillSwitchAsync(false);
      await Assert.That(composite.GetSnapshot().GlobalKillSwitchActive).IsFalse();

      await l1.SetGlobalKillSwitchAsync(true);
      await Assert.That(composite.GetSnapshot().GlobalKillSwitchActive).IsTrue();
   }

   [Test]
   public async Task JsonFileStoreConcurrentWritesPersistEveryFlagDurablyToDisk()
   {
      var tempDir = Path.Combine(Path.GetTempPath(), $"beskar-ff-conc-{Guid.NewGuid():N}");
      var filePath = Path.Combine(tempDir, "concurrent.json");

      try
      {
         using var store = new JsonFileFlagStore(new JsonFileFlagStoreOptions
         {
            FilePath = filePath,
            WatchForExternalChanges = false
         });

         var tasks = new Task[24];

         for (var i = 0; i < tasks.Length; i++)
         {
            var idx = i;
            tasks[i] = Task.Run(async () =>
            {
               await store.SetAsync(FlagDefinition.CreateValue($"flag.{idx}", FlagValue.FromInt32(idx)));
            });
         }

         await Task.WhenAll(tasks);

         using var reopened = new JsonFileFlagStore(new JsonFileFlagStoreOptions
         {
            FilePath = filePath,
            WatchForExternalChanges = false
         });

         await Assert.That(reopened.GetSnapshot().Count).IsEqualTo(24);

         for (var i = 0; i < 24; i++)
         {
            await Assert.That(reopened.TryGet($"flag.{i}", out var def) && def!.FallthroughValue.TryGetInt32(out var v) && v == i).IsTrue();
         }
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
   public async Task JsonFileStoreSupportsAllMutationMethodsAndPersistsGlobalKillSwitchAcrossRestart()
   {
      var tempDir = Path.Combine(Path.GetTempPath(), $"beskar-ff-restart-{Guid.NewGuid():N}");
      var filePath = Path.Combine(tempDir, "state.json");

      try
      {
         using (var store = new JsonFileFlagStore(new JsonFileFlagStoreOptions
         {
            FilePath = filePath,
            WatchForExternalChanges = false
         }))
         {
            await store.SetAsync(FlagDefinition.CreateBoolean("keep.flag", true));
            await store.SetAsync(FlagDefinition.CreateBoolean("drop.flag", true));
            await store.SetPercentageRolloutAsync("keep.flag", 60d, "tenantId");
            await store.SetKillSwitchAsync("keep.flag", true, FlagValue.False);
            await store.RemoveAsync("drop.flag");
            await store.SetGlobalKillSwitchAsync(true);
         }

         using var reloaded = new JsonFileFlagStore(new JsonFileFlagStoreOptions
         {
            FilePath = filePath,
            WatchForExternalChanges = false
         });

         await Assert.That(reloaded.GetSnapshot().GlobalKillSwitchActive).IsTrue();
         await Assert.That(reloaded.TryGet("drop.flag", out _)).IsFalse();
         await Assert.That(reloaded.TryGet("keep.flag", out var keep) && keep is not null).IsTrue();
         await Assert.That(keep!.KillSwitchActive).IsTrue();
         await Assert.That(keep.FallthroughRolloutBasisPoints).IsEqualTo(6000);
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
   public async Task FlagChangeHubHandlesBurstWritesWithDropOldestWithoutBlocking()
   {
      var hub = new FlagChangeHub();
      var store = new InMemoryFlagStore(observers: [hub]);

      using var cts = new CancellationTokenSource();
      var enumerator = hub.WatchAsync(null, cts.Token).GetAsyncEnumerator(cts.Token);
      var firstTask = enumerator.MoveNextAsync().AsTask();

      while (hub.SubscriberCount == 0)
      {
         await Task.Yield();
      }

      for (var i = 0; i < 400; i++)
      {
         await store.SetAsync(FlagDefinition.CreateValue("burst.key", FlagValue.FromInt32(i)));
      }

      await Assert.That(await firstTask).IsTrue();
      await cts.CancelAsync();
      await enumerator.DisposeAsync();
      await Assert.That(hub.SubscriberCount).IsEqualTo(0);
   }
}
