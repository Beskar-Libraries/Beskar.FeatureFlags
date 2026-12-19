using System.Globalization;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.EntityFrameworkCore.Context;
using Beskar.FeatureFlags.EntityFrameworkCore.Entities;
using Beskar.FeatureFlags.EntityFrameworkCore.Mapping;
using Beskar.FeatureFlags.EntityFrameworkCore.Options;
using Beskar.FeatureFlags.EntityFrameworkCore.Stores;
using Beskar.FeatureFlags.EntityFrameworkCore.Tests.Fixtures;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Observability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Tests;

public sealed class EfCoreComprehensiveTests
{
   [Test]
   [Arguments(FlagValueKind.Boolean)]
   [Arguments(FlagValueKind.Int32)]
   [Arguments(FlagValueKind.Int64)]
   [Arguments(FlagValueKind.Double)]
   [Arguments(FlagValueKind.Decimal)]
   [Arguments(FlagValueKind.String)]
   [Arguments(FlagValueKind.TimeSpan)]
   [Arguments(FlagValueKind.DateTimeOffset)]
   [Arguments(FlagValueKind.Json)]
   public async Task RoundTripsEveryFlagValueKindWithRulesSchedulesPrerequisitesAndVariants(FlagValueKind kind)
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var writerProvider = db.BuildProvider();
      await using var readerProvider = db.BuildProvider();

      var writer = db.GetStore(writerProvider);
      var reader = db.GetStore(readerProvider);

      await writer.InitializeAsync();

      var value = CreateSampleValue(kind);
      var start = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
      var end = new DateTimeOffset(2027, 4, 1, 0, 0, 0, TimeSpan.Zero);

      var def = new FlagDefinition
      {
         Key = $"ef.kind.{kind.ToFastString()}",
         Namespace = "billing",
         ValueKind = kind,
         Enabled = true,
         KillSwitchActive = false,
         KillSwitchValue = value,
         OffValue = value,
         FallthroughValue = value,
         FallthroughVariantKey = "primary",
         FallthroughRolloutBasisPoints = 7500,
         BucketAttribute = "tenantId",
         BucketingSalt = "salt-ef",
         Rules =
         [
            new FlagRule
            {
               Id = "rule-1",
               ServeValue = value,
               VariantKey = "vip",
               Conditions = [FlagCondition.Equal("region", "eu-central")]
            }
         ],
         Prerequisites =
         [
            new FlagPrerequisite { FlagKey = "root.enabled", ExpectedValue = FlagValue.True }
         ],
         Schedule = new FlagScheduleWindow(start, end),
         Description = "Persisted test flag",
         Tags = ["ef", kind.ToFastString()]
      };

      await writer.SetAsync(def, FlagMutationContext.By("tester", "persist"));
      await reader.InitializeAsync();

      await Assert.That(reader.TryGet(def.Key, out var hydrated) && hydrated is not null).IsTrue();
      await Assert.That(hydrated!.ValueKind).IsEqualTo(kind);
      await Assert.That(hydrated.FallthroughValue).IsEqualTo(value);
      await Assert.That(hydrated.Namespace).IsEqualTo("billing");
      await Assert.That(hydrated.BucketingSalt).IsEqualTo("salt-ef");
      await Assert.That(hydrated.Rules.Count).IsEqualTo(1);
      await Assert.That(hydrated.Prerequisites.Count).IsEqualTo(1);
      await Assert.That(hydrated.Schedule).IsEqualTo(new FlagScheduleWindow(start, end));
      await Assert.That(hydrated.Tags.Count).IsEqualTo(2);

      var direct = await reader.FindInDatabaseAsync(def.Key);
      await Assert.That(direct).IsNotNull();
      await Assert.That(direct!.FallthroughValue).IsEqualTo(value);
   }

   [Test]
   [Arguments(512)]
   [Arguments(1024)]
   [Arguments(1025)]
   [Arguments(4096)]
   public async Task LargeStringAndJsonPayloadsTruncatePreviewColumnWhilePreservingFullDefinition(int payloadLength)
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider();

      var store = db.GetStore(provider);
      await store.InitializeAsync();

      var huge = new string('x', payloadLength);
      var def = FlagDefinition.CreateValue("large.payload", FlagValue.FromString(huge));
      var entity = FlagEntityMapper.ToEntity(def);

      await Assert.That(entity.FallthroughValueText.Length).IsLessThanOrEqualTo(1024);

      await store.SetAsync(def);

      var reloaded = await store.FindInDatabaseAsync("large.payload");
      await Assert.That(reloaded).IsNotNull();
      await Assert.That(reloaded!.FallthroughValue.TryGetString(out var text) && text.Length == payloadLength).IsTrue();
   }

   [Test]
   [Arguments("set")]
   [Arguments("remove")]
   [Arguments("kill")]
   [Arguments("rollout")]
   [Arguments("global-kill-off")]
   [Arguments("replace-all-null-gk")]
   public async Task LocalWriteAfterExternalGlobalKillNeverMasksExternalRefresh(string localOperation)
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var providerA = db.BuildProvider();
      await using var providerB = db.BuildProvider();

      var storeA = db.GetStore(providerA);
      var storeB = db.GetStore(providerB);

      await storeA.InitializeAsync();
      await storeA.SetAsync(FlagDefinition.CreateBoolean("shared.target", true));
      await storeA.SetAsync(FlagDefinition.CreateBoolean("shared.extra", true));
      await storeB.InitializeAsync();

      await storeA.SetAsync(FlagDefinition.CreateBoolean("external.added", true));
      await storeA.SetGlobalKillSwitchAsync(true, FlagMutationContext.By("ic-a", "Freeze"));

      switch (localOperation)
      {
         case "set":
            await storeB.SetAsync(FlagDefinition.CreateBoolean("local.flag", true));
            break;

         case "remove":
            await storeB.RemoveAsync("shared.extra");
            break;

         case "kill":
            await storeB.SetKillSwitchAsync("shared.target", true, FlagValue.False);
            break;

         case "rollout":
            await storeB.SetPercentageRolloutAsync("shared.target", 50d);
            break;

         case "global-kill-off":
            await storeB.SetGlobalKillSwitchAsync(false);
            break;

         case "replace-all-null-gk":
            await storeB.ReplaceAllAsync([FlagDefinition.CreateBoolean("shared.target", true)], globalKillSwitchActive: null);
            break;
      }

      var refreshed = await storeB.RefreshFromDatabaseAsync();

      await Assert.That(refreshed).IsTrue();
      await Assert.That(storeB.TryGet("external.added", out _)).IsEqualTo(localOperation != "replace-all-null-gk");

      if (localOperation != "global-kill-off")
      {
         await Assert.That(storeB.GetSnapshot().GlobalKillSwitchActive).IsTrue();
      }
   }

   [Test]
   [Arguments("set")]
   [Arguments("remove")]
   [Arguments("kill")]
   [Arguments("global-kill")]
   [Arguments("rollout")]
   [Arguments("replace-all")]
   public async Task RemoteMqttSkipModeBypassesDatabaseWritesAcrossAllMutations(string operation)
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider(o => o.PersistRemoteMqttUpdates = false);

      var store = db.GetStore(provider);
      await store.InitializeAsync();
      await store.SetAsync(FlagDefinition.CreateBoolean("base.flag", true));

      var remoteMutation = FlagMutationContext.By("peer", "mqtt sync", "mqtt:node-2");
      var dbVersionBefore = store.LastObservedDatabaseVersion;

      switch (operation)
      {
         case "set":
            await store.SetAsync(FlagDefinition.CreateBoolean("mqtt.only", true), remoteMutation);
            await Assert.That(store.TryGet("mqtt.only", out _)).IsTrue();
            await Assert.That(await store.FindInDatabaseAsync("mqtt.only")).IsNull();
            break;

         case "remove":
            await store.RemoveAsync("base.flag", remoteMutation);
            await Assert.That(store.TryGet("base.flag", out _)).IsFalse();
            await Assert.That(await store.FindInDatabaseAsync("base.flag")).IsNotNull();
            break;

         case "kill":
            await store.SetKillSwitchAsync("base.flag", true, FlagValue.False, remoteMutation);
            await Assert.That(store.TryGet("base.flag", out var killed) && killed!.KillSwitchActive).IsTrue();
            await Assert.That((await store.FindInDatabaseAsync("base.flag"))!.KillSwitchActive).IsFalse();
            break;

         case "global-kill":
            await store.SetGlobalKillSwitchAsync(true, remoteMutation);
            await Assert.That(store.GetSnapshot().GlobalKillSwitchActive).IsTrue();
            break;

         case "rollout":
            await store.SetPercentageRolloutAsync("base.flag", 30d, null, remoteMutation);
            await Assert.That(store.TryGet("base.flag", out var rolled) && rolled!.FallthroughRolloutBasisPoints == 3000).IsTrue();
            await Assert.That((await store.FindInDatabaseAsync("base.flag"))!.FallthroughRolloutBasisPoints).IsNull();
            break;

         case "replace-all":
            await store.ReplaceAllAsync([FlagDefinition.CreateBoolean("remote.snap", true)], true, remoteMutation);
            await Assert.That(store.TryGet("remote.snap", out _)).IsTrue();
            await Assert.That(await store.FindInDatabaseAsync("remote.snap")).IsNull();
            break;
      }

      await Assert.That(store.LastObservedDatabaseVersion).IsEqualTo(dbVersionBefore);
   }

   [Test]
   [Arguments("set")]
   [Arguments("remove")]
   [Arguments("kill")]
   [Arguments("global-kill")]
   [Arguments("rollout")]
   [Arguments("replace-all")]
   public async Task RemoteMqttPersistModePersistsAllMutationsToDatabase(string operation)
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider(o => o.PersistRemoteMqttUpdates = true);

      var store = db.GetStore(provider);
      await store.InitializeAsync();
      await store.SetAsync(FlagDefinition.CreateBoolean("base.flag", true));

      var remoteMutation = FlagMutationContext.By("peer", "mqtt persist", "mqtt:node-7");
      var dbVersionBefore = store.LastObservedDatabaseVersion;

      switch (operation)
      {
         case "set":
            await store.SetAsync(FlagDefinition.CreateBoolean("mqtt.saved", true), remoteMutation);
            await Assert.That(await store.FindInDatabaseAsync("mqtt.saved")).IsNotNull();
            break;

         case "remove":
            await store.RemoveAsync("base.flag", remoteMutation);
            await Assert.That(await store.FindInDatabaseAsync("base.flag")).IsNull();
            break;

         case "kill":
            await store.SetKillSwitchAsync("base.flag", true, FlagValue.False, remoteMutation);
            await Assert.That((await store.FindInDatabaseAsync("base.flag"))!.KillSwitchActive).IsTrue();
            break;

         case "global-kill":
            await store.SetGlobalKillSwitchAsync(true, remoteMutation);
            await store.RefreshFromDatabaseAsync(force: true);
            await Assert.That(store.GetSnapshot().GlobalKillSwitchActive).IsTrue();
            break;

         case "rollout":
            await store.SetPercentageRolloutAsync("base.flag", 45d, "tenantId", remoteMutation);
            await Assert.That((await store.FindInDatabaseAsync("base.flag"))!.FallthroughRolloutBasisPoints).IsEqualTo(4500);
            break;

         case "replace-all":
            await store.ReplaceAllAsync([FlagDefinition.CreateBoolean("remote.all", true)], true, remoteMutation);
            await Assert.That(await store.FindInDatabaseAsync("remote.all")).IsNotNull();
            await Assert.That(await store.FindInDatabaseAsync("base.flag")).IsNull();
            break;
      }

      await Assert.That(store.LastObservedDatabaseVersion).IsGreaterThan(dbVersionBefore);
   }

   [Test]
   public async Task RemoveAsyncEvictsCacheOnlyFlagWhenDatabaseRowIsAbsent()
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider(o => o.PersistRemoteMqttUpdates = false);

      var store = db.GetStore(provider);
      await store.InitializeAsync();

      await store.SetAsync(
         FlagDefinition.CreateBoolean("cache.only", true),
         FlagMutationContext.By("peer", "remote", "mqtt:node-3"));

      await Assert.That(store.TryGet("cache.only", out _)).IsTrue();
      await Assert.That(await store.FindInDatabaseAsync("cache.only")).IsNull();

      var removed = await store.RemoveAsync("cache.only", FlagMutationContext.By("admin"));

      await Assert.That(removed).IsTrue();
      await Assert.That(store.TryGet("cache.only", out _)).IsFalse();
   }

   [Test]
   public async Task StateVersionAndFlagVersionEnforceOptimisticConcurrencyTokens()
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider();

      var factory = provider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>();
      var store = db.GetStore(provider);

      await store.InitializeAsync();
      await store.SetAsync(FlagDefinition.CreateBoolean("conc.flag", true));

      await using var ctx1 = await factory.CreateDbContextAsync();
      await using var ctx2 = await factory.CreateDbContextAsync();

      var state1 = await ctx1.FlagStates.FirstAsync(static s => s.Id == FlagSystemStateEntity.DefaultRowId);
      var state2 = await ctx2.FlagStates.FirstAsync(static s => s.Id == FlagSystemStateEntity.DefaultRowId);

      state1.StateVersion++;
      state1.GlobalKillSwitchActive = true;
      await ctx1.SaveChangesAsync();

      state2.StateVersion++;
      state2.GlobalKillSwitchActive = false;

      await Assert.That(async () => await ctx2.SaveChangesAsync()).Throws<DbUpdateConcurrencyException>();

      await using var fCtx1 = await factory.CreateDbContextAsync();
      await using var fCtx2 = await factory.CreateDbContextAsync();

      var flag1 = await fCtx1.Flags.FirstAsync(static f => f.Key == "conc.flag");
      var flag2 = await fCtx2.Flags.FirstAsync(static f => f.Key == "conc.flag");

      flag1.Version++;
      flag1.Enabled = false;
      await fCtx1.SaveChangesAsync();

      flag2.Version++;
      flag2.Enabled = true;

      await Assert.That(async () => await fCtx2.SaveChangesAsync()).Throws<DbUpdateConcurrencyException>();
   }

   [Test]
   [Arguments("InitializeAsync")]
   [Arguments("RefreshFromDatabaseAsync")]
   [Arguments("LoadAllFromDatabaseAsync")]
   [Arguments("FindInDatabaseAsync")]
   [Arguments("SetAsync")]
   [Arguments("RemoveAsync")]
   [Arguments("SetKillSwitchAsync")]
   [Arguments("SetGlobalKillSwitchAsync")]
   [Arguments("SetPercentageRolloutAsync")]
   [Arguments("ReplaceAllAsync")]
   public async Task DisposedStoreThrowsObjectDisposedExceptionOnEveryOperation(string method)
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider();

      var store = db.GetStore(provider);
      await store.DisposeAsync();

      Func<Task> action = method switch
      {
         "InitializeAsync" => () => store.InitializeAsync().AsTask(),
         "RefreshFromDatabaseAsync" => () => store.RefreshFromDatabaseAsync().AsTask(),
         "LoadAllFromDatabaseAsync" => () => store.LoadAllFromDatabaseAsync().AsTask(),
         "FindInDatabaseAsync" => () => store.FindInDatabaseAsync("k").AsTask(),
         "SetAsync" => () => store.SetAsync(FlagDefinition.CreateBoolean("k", true)).AsTask(),
         "RemoveAsync" => () => store.RemoveAsync("k").AsTask(),
         "SetKillSwitchAsync" => () => store.SetKillSwitchAsync("k", true).AsTask(),
         "SetGlobalKillSwitchAsync" => () => store.SetGlobalKillSwitchAsync(true).AsTask(),
         "SetPercentageRolloutAsync" => () => store.SetPercentageRolloutAsync("k", 50d).AsTask(),
         _ => () => store.ReplaceAllAsync([]).AsTask()
      };

      await Assert.That(action).Throws<ObjectDisposedException>();
   }

   [Test]
   [Arguments("flags_a", "state_a")]
   [Arguments("flags_b", "state_b")]
   [Arguments("custom_flags_1", "custom_state_1")]
   [Arguments("custom_flags_2", "custom_state_2")]
   public async Task DistinctCustomTableConfigurationsCreateAndPersistToIndependentTables(
      string flagsTable,
      string stateTable)
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync(o =>
      {
         o.FlagsTableName = flagsTable;
         o.StateTableName = stateTable;
      });

      await using var provider = db.BuildProvider(o =>
      {
         o.FlagsTableName = flagsTable;
         o.StateTableName = stateTable;
      });

      var store = db.GetStore(provider);
      await store.InitializeAsync();
      await store.SetAsync(FlagDefinition.CreateValue("tbl.key", FlagValue.FromString(flagsTable)));

      var factory = provider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>();
      await using var ctx = await factory.CreateDbContextAsync();

      await Assert.That(ctx.Model.FindEntityType(typeof(FlagRecordEntity))!.GetTableName()).IsEqualTo(flagsTable);
      await Assert.That(ctx.Model.FindEntityType(typeof(FlagSystemStateEntity))!.GetTableName()).IsEqualTo(stateTable);

      var loaded = await store.FindInDatabaseAsync("tbl.key");
      await Assert.That(loaded).IsNotNull();
      await Assert.That(loaded!.FallthroughValue).IsEqualTo(FlagValue.FromString(flagsTable));
   }

   [Test]
   public async Task LoadAllFromDatabaseReturnsAlphabeticallyOrderedDefinitionsAndForceRefreshAlwaysReloads()
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider();

      var store = db.GetStore(provider);
      await store.InitializeAsync();

      await store.SetAsync(FlagDefinition.CreateBoolean("z.flag", true));
      await store.SetAsync(FlagDefinition.CreateBoolean("a.flag", true));
      await store.SetAsync(FlagDefinition.CreateBoolean("m.flag", true));

      var all = await store.LoadAllFromDatabaseAsync();
      await Assert.That(all.Select(static f => f.Key).ToArray()).IsEquivalentTo(["a.flag", "m.flag", "z.flag"]);

      await Assert.That(await store.RefreshFromDatabaseAsync(force: false)).IsFalse();
      await Assert.That(await store.RefreshFromDatabaseAsync(force: true)).IsTrue();
   }

   [Test]
   public async Task ObserversMetricsAndRuntimeAddRemoveObserverWorkWithEfCoreStore()
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider();

      var store = db.GetStore(provider);
      var metrics = provider.GetRequiredService<FlagMetrics>();
      var evaluator = provider.GetRequiredService<IFlagEvaluator>();
      var observer = new RecordingEfChangeObserver();

      await store.InitializeAsync();
      store.AddObserver(observer);

      await store.SetAsync(FlagDefinition.CreateValue("m.count", FlagValue.FromInt32(10)));
      await store.SetKillSwitchAsync("m.count", true, FlagValue.FromInt32(0));

      var eval = evaluator.EvaluateInt32("m.count");
      await Assert.That(eval.Value).IsEqualTo(0);
      await Assert.That(eval.Reason).IsEqualTo(FlagEvaluationReason.KillSwitch);
      await Assert.That(observer.Events.Count).IsEqualTo(2);

      store.RemoveObserver(observer);
      await store.SetKillSwitchAsync("m.count", false);
      await Assert.That(observer.Events.Count).IsEqualTo(2);

      var snap = metrics.CaptureSnapshot();
      await Assert.That(snap.Mutations).IsGreaterThanOrEqualTo(3);
      await Assert.That(snap.KillSwitchHits).IsEqualTo(1);
   }

   [Test]
   public async Task ReplaceAllWithGlobalKillSwitchExplicitTrueAdvancesObservedVersionAndSyncsPeers()
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var providerA = db.BuildProvider();
      await using var providerB = db.BuildProvider();

      var storeA = db.GetStore(providerA);
      var storeB = db.GetStore(providerB);

      await storeA.InitializeAsync();
      await storeB.InitializeAsync();

      await storeA.SetAsync(FlagDefinition.CreateBoolean("old.flag", true));

      await storeB.ReplaceAllAsync(
         [
            FlagDefinition.CreateBoolean("new.a", true),
            FlagDefinition.CreateBoolean("new.b", false)
         ],
         globalKillSwitchActive: true);

      await Assert.That(await storeB.RefreshFromDatabaseAsync(force: false)).IsFalse();
      await Assert.That(await storeA.RefreshFromDatabaseAsync(force: false)).IsTrue();
      await Assert.That(storeA.GetSnapshot().GlobalKillSwitchActive).IsTrue();
      await Assert.That(storeA.TryGet("old.flag", out _)).IsFalse();
      await Assert.That(storeA.TryGet("new.a", out _)).IsTrue();
      await Assert.That(storeA.TryGet("new.b", out _)).IsTrue();
   }

   [Test]
   public async Task SetKillSwitchAndRolloutSyncContentEvenWhenDbVersionMatchesStaleCacheVersion()
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var providerA = db.BuildProvider();
      await using var providerB = db.BuildProvider();

      var storeA = db.GetStore(providerA);
      var storeB = db.GetStore(providerB);

      await storeA.InitializeAsync();
      await storeB.InitializeAsync();

      await storeA.SetAsync(FlagDefinition.CreateValue("same.ver", FlagValue.FromString("initial")));
      await storeB.RefreshFromDatabaseAsync();

      await storeA.ReplaceAllAsync([FlagDefinition.CreateValue("same.ver", FlagValue.FromString("replaced"))]);

      var killed = await storeB.SetKillSwitchAsync("same.ver", true, FlagValue.FromString("safe"));

      await Assert.That(killed).IsNotNull();
      await Assert.That(killed!.FallthroughValue).IsEqualTo(FlagValue.FromString("replaced"));
      await Assert.That(killed.KillSwitchActive).IsTrue();
      await Assert.That(killed.KillSwitchValue).IsEqualTo(FlagValue.FromString("safe"));
   }

   [Test]
   [Arguments(null)]
   [Arguments("")]
   [Arguments("   ")]
   [Arguments("{not-json")]
   [Arguments("[]")]
   [Arguments("{\"key\":123}")]
   public async Task EntityMapperTryToDefinitionRejectsCorruptOrBlankJsonSafely(string? corruptJson)
   {
      var entity = new FlagRecordEntity
      {
         Key = "corrupt.flag",
         Namespace = "default",
         ValueKind = "Boolean",
         Enabled = true,
         FallthroughValueText = "true",
         DefinitionJson = corruptJson!
      };

      var parsed = FlagEntityMapper.TryToDefinition(entity, out var definition);

      await Assert.That(parsed).IsFalse();
      await Assert.That(definition).IsNull();
   }

   [Test]
   public async Task EntityMapperApplyToEntityUpdatesAllColumnsInPlaceAndTruncatesPreview()
   {
      var initial = FlagDefinition.CreateValue("map.target", FlagValue.FromString("small"), @namespace: "ns-a", description: "v1")
         .WithStamp(1, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), "alice");

      var entity = FlagEntityMapper.ToEntity(initial);

      var hugeText = new string('z', 2048);
      var updated = FlagDefinition.CreateValue("map.target", FlagValue.FromString(hugeText), @namespace: "ns-b", description: "v2")
         .WithKillSwitch(true, FlagValue.FromString("safe"))
         .WithStamp(9, new DateTimeOffset(2026, 2, 2, 0, 0, 0, TimeSpan.Zero), "bob");

      FlagEntityMapper.ApplyToEntity(entity, updated);

      await Assert.That(entity.Key).IsEqualTo("map.target");
      await Assert.That(entity.Namespace).IsEqualTo("ns-b");
      await Assert.That(entity.ValueKind).IsEqualTo("String");
      await Assert.That(entity.Enabled).IsTrue();
      await Assert.That(entity.KillSwitchActive).IsTrue();
      await Assert.That(entity.Description).IsEqualTo("v2");
      await Assert.That(entity.Version).IsEqualTo(9L);
      await Assert.That(entity.UpdatedBy).IsEqualTo("bob");
      await Assert.That(entity.FallthroughValueText.Length).IsEqualTo(1024);

      var roundTripped = FlagEntityMapper.TryToDefinition(entity, out var restored);
      await Assert.That(roundTripped).IsTrue();
      await Assert.That(restored!.FallthroughValue.TryGetString(out var text) && text.Length == 2048).IsTrue();
   }

   [Test]
   [Arguments(-10d, 0, false)]
   [Arguments(0d, 0, false)]
   [Arguments(0.01d, 1, true)]
   [Arguments(12.34d, 1234, true)]
   [Arguments(50d, 5000, true)]
   [Arguments(99.99d, 9999, true)]
   [Arguments(100d, 10000, true)]
   [Arguments(250d, 10000, true)]
   public async Task PercentageRolloutPersistsExactBasisPointsAndEnabledStateAcrossRehydration(
      double inputPercentage,
      int expectedBasisPoints,
      bool expectedEnabled)
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var writerProvider = db.BuildProvider();
      await using var readerProvider = db.BuildProvider();

      var writer = db.GetStore(writerProvider);
      var reader = db.GetStore(readerProvider);

      await writer.InitializeAsync();
      await writer.SetAsync(FlagDefinition.CreateBoolean("roll.pct", true));

      var updated = await writer.SetPercentageRolloutAsync("roll.pct", inputPercentage, "userId", FlagMutationContext.By("pm"));

      await Assert.That(updated).IsNotNull();
      await Assert.That(updated!.FallthroughRolloutBasisPoints).IsEqualTo(expectedBasisPoints);
      await Assert.That(updated.Enabled).IsEqualTo(expectedEnabled);
      await Assert.That(updated.BucketAttribute).IsEqualTo("userId");

      await reader.InitializeAsync();
      await Assert.That(reader.TryGet("roll.pct", out var hydrated) && hydrated is not null).IsTrue();
      await Assert.That(hydrated!.FallthroughRolloutBasisPoints).IsEqualTo(expectedBasisPoints);
      await Assert.That(hydrated.Enabled).IsEqualTo(expectedEnabled);
      await Assert.That(hydrated.BucketAttribute).IsEqualTo("userId");
   }

   [Test]
   public async Task MissingKeyOperationsReturnNullOrFalseWithoutAdvancingDatabaseVersion()
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider();

      var store = db.GetStore(provider);
      await store.InitializeAsync();

      var versionBefore = store.LastObservedDatabaseVersion;

      await Assert.That(await store.FindInDatabaseAsync("does.not.exist")).IsNull();
      await Assert.That(await store.RemoveAsync("does.not.exist")).IsFalse();
      await Assert.That(await store.SetKillSwitchAsync("does.not.exist", true)).IsNull();
      await Assert.That(await store.SetPercentageRolloutAsync("does.not.exist", 50d)).IsNull();
      await Assert.That(store.LastObservedDatabaseVersion).IsEqualTo(versionBefore);
   }

   [Test]
   public async Task ScopedDbContextRegistrationWorksWithoutDbContextFactoryUnderValidateScopes()
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var scopedProvider = db.BuildScopedProvider();
      await using var peerProvider = db.BuildScopedProvider();

      var storeA = db.GetStore(scopedProvider);
      var storeB = db.GetStore(peerProvider);

      await storeA.InitializeAsync();
      await storeB.InitializeAsync();

      await storeA.SetAsync(FlagDefinition.CreateValue("scoped.key", FlagValue.FromInt32(777), @namespace: "scoped"));
      await storeA.SetKillSwitchAsync("scoped.key", true, FlagValue.FromInt32(0));

      var refreshed = await storeB.RefreshFromDatabaseAsync();

      await Assert.That(refreshed).IsTrue();
      await Assert.That(storeB.TryGet("scoped.key", out var hydrated) && hydrated is not null).IsTrue();
      await Assert.That(hydrated!.KillSwitchActive).IsTrue();
      await Assert.That(hydrated.KillSwitchValue).IsEqualTo(FlagValue.FromInt32(0));
   }

   [Test]
   public async Task CorruptDatabaseRowIsSkippedSafelyDuringLoadAndRefreshWhileValidRowsLoad()
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider();

      var factory = provider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>();
      var store = db.GetStore(provider);
      await store.InitializeAsync();

      await store.SetAsync(FlagDefinition.CreateBoolean("healthy.flag", true));

      await using (var ctx = await factory.CreateDbContextAsync())
      {
         ctx.Flags.Add(new FlagRecordEntity
         {
            Key = "broken.row",
            Namespace = "default",
            ValueKind = "Boolean",
            Enabled = true,
            FallthroughValueText = "true",
            DefinitionJson = "{corrupt-json",
            Version = 1,
            UpdatedAtUtc = DateTimeOffset.UtcNow
         });
         await ctx.SaveChangesAsync();
      }

      var all = await store.LoadAllFromDatabaseAsync();
      await Assert.That(all.Count).IsEqualTo(1);
      await Assert.That(all[0].Key).IsEqualTo("healthy.flag");
      await Assert.That(await store.FindInDatabaseAsync("broken.row")).IsNull();

      await Assert.That(await store.RefreshFromDatabaseAsync(force: true)).IsTrue();
      await Assert.That(store.TryGet("healthy.flag", out _)).IsTrue();
      await Assert.That(store.TryGet("broken.row", out _)).IsFalse();
   }

   [Test]
   public async Task ParallelDistinctKeyWritesPersistAllRowsCleanlyWithMonotonicStateVersion()
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider();

      var store = db.GetStore(provider);
      await store.InitializeAsync();

      var tasks = new Task[12];

      for (var i = 0; i < tasks.Length; i++)
      {
         var idx = i;
         tasks[i] = store.SetAsync(
            FlagDefinition.CreateValue($"parallel.{idx:D2}", FlagValue.FromInt32(idx), @namespace: "load"),
            FlagMutationContext.By($"worker-{idx}")).AsTask();
      }

      await Task.WhenAll(tasks);

      var all = await store.LoadAllFromDatabaseAsync();
      await Assert.That(all.Count).IsEqualTo(12);
      await Assert.That(store.LastObservedDatabaseVersion).IsGreaterThanOrEqualTo(12L);

      for (var i = 0; i < 12; i++)
      {
         var key = $"parallel.{i:D2}";
         await Assert.That(store.TryGet(key, out var def) && def!.FallthroughValue.TryGetInt32(out var v) && v == i).IsTrue();
      }
   }

   [Test]
   public async Task InitializeAsyncAndDisposeAsyncAreIdempotentAcrossRepeatedCalls()
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var provider = db.BuildProvider();

      var store = db.GetStore(provider);

      await store.InitializeAsync();
      await store.InitializeAsync();
      await store.SetAsync(FlagDefinition.CreateBoolean("idem.flag", true));

      await Assert.That(store.TryGet("idem.flag", out _)).IsTrue();

      await store.DisposeAsync();
      await store.DisposeAsync();
   }

   [Test]
   [Arguments(true, false)]
   [Arguments(false, true)]
   public async Task GlobalKillSwitchTogglePersistsAcrossIndependentStoreInstances(bool firstState, bool secondState)
   {
      await using var db = await InMemorySqliteDatabase.CreateAsync();
      await using var writerProvider = db.BuildProvider();
      await using var readerProvider = db.BuildProvider();

      var writer = db.GetStore(writerProvider);
      var reader = db.GetStore(readerProvider);

      await writer.InitializeAsync();
      await reader.InitializeAsync();

      await writer.SetGlobalKillSwitchAsync(firstState, FlagMutationContext.By("ic", "step-1"));
      await reader.RefreshFromDatabaseAsync();
      await Assert.That(reader.GetSnapshot().GlobalKillSwitchActive).IsEqualTo(firstState);

      await writer.SetGlobalKillSwitchAsync(secondState, FlagMutationContext.By("ic", "step-2"));
      await reader.RefreshFromDatabaseAsync();
      await Assert.That(reader.GetSnapshot().GlobalKillSwitchActive).IsEqualTo(secondState);
   }

   private static FlagValue CreateSampleValue(FlagValueKind kind)
      => kind switch
      {
         FlagValueKind.Boolean => FlagValue.True,
         FlagValueKind.Int32 => FlagValue.FromInt32(42),
         FlagValueKind.Int64 => FlagValue.FromInt64(9_000_000_001L),
         FlagValueKind.Double => FlagValue.FromDouble(3.125d),
         FlagValueKind.Decimal => FlagValue.FromDecimal(decimal.Parse("123.456789", CultureInfo.InvariantCulture)),
         FlagValueKind.String => FlagValue.FromString("hello-ef"),
         FlagValueKind.TimeSpan => FlagValue.FromTimeSpan(TimeSpan.FromSeconds(35)),
         FlagValueKind.DateTimeOffset => FlagValue.FromDateTimeOffset(new DateTimeOffset(2028, 3, 15, 10, 0, 0, TimeSpan.Zero)),
         FlagValueKind.Json => FlagValue.FromJson("{\"limit\":100,\"mode\":\"burst\"}"),
         _ => FlagValue.None
      };
}
