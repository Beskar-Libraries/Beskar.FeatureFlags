using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Context;
using Beskar.FeatureFlags.EntityFrameworkCore.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Entities;
using Beskar.FeatureFlags.EntityFrameworkCore.Stores;
using Beskar.FeatureFlags.EntityFrameworkCore.Tests.Fixtures;
using Beskar.FeatureFlags.Observability;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Tests;

public sealed class EfCoreFlagStoreEdgeCaseTests
{
   [Test]
   public async Task StaleLocalCacheSyncsDatabaseVersionOnKillSwitchAndRollout()
   {
      var dbPath = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-ver-{Guid.NewGuid():N}.db");

      try
      {
         var connStr = $"Data Source={dbPath}";

         var servicesA = new ServiceCollection();
         servicesA.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         servicesA.AddBeskarFeatureFlags().UseEfCoreStore<BeskarFeatureFlagsDbContext>();

         var servicesB = new ServiceCollection();
         servicesB.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         servicesB.AddBeskarFeatureFlags().UseEfCoreStore<BeskarFeatureFlagsDbContext>();

         await using var providerA = servicesA.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
         await using var providerB = servicesB.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         await using (var db = await providerA.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync())
         {
            await db.Database.EnsureCreatedAsync();
         }

         var storeA = providerA.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
         var storeB = providerB.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();

         await storeA.InitializeAsync();
         await storeB.InitializeAsync();

         await storeA.SetAsync(FlagDefinition.CreateBoolean("sync.flag", true));
         await storeB.RefreshFromDatabaseAsync();

         await storeB.SetAsync(FlagDefinition.CreateBoolean("sync.flag", false));
         await storeB.SetAsync(FlagDefinition.CreateBoolean("sync.flag", true));
         await storeB.SetAsync(FlagDefinition.CreateBoolean("sync.flag", false));

         var killedOnA = await storeA.SetKillSwitchAsync("sync.flag", true, FlagValue.False);
         await Assert.That(killedOnA).IsNotNull();
         await Assert.That(killedOnA!.Version).IsEqualTo(5);

         var rolledOnA = await storeA.SetPercentageRolloutAsync("sync.flag", 40d);
         await Assert.That(rolledOnA).IsNotNull();
         await Assert.That(rolledOnA!.Version).IsEqualTo(6);
         await Assert.That(rolledOnA.FallthroughRolloutBasisPoints).IsEqualTo(4000);

         var dbRow = await storeB.FindInDatabaseAsync("sync.flag");
         await Assert.That(dbRow).IsNotNull();
         await Assert.That(dbRow!.Version).IsEqualTo(6);
      }
      finally
      {
         SqliteConnection.ClearAllPools();

         if (File.Exists(dbPath))
         {
            File.Delete(dbPath);
         }
      }
   }

   [Test]
   [Timeout(8000)]
   public async Task BackgroundPollingAutomaticallyDetectsExternalDatabaseChanges(CancellationToken ct)
   {
      var dbPath = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-poll-{Guid.NewGuid():N}.db");

      try
      {
         var connStr = $"Data Source={dbPath}";

         var writerServices = new ServiceCollection();
         writerServices.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         writerServices.AddBeskarFeatureFlags().UseEfCoreStore<BeskarFeatureFlagsDbContext>();

         var pollerServices = new ServiceCollection();
         pollerServices.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         pollerServices.AddBeskarFeatureFlags()
            .UseEfCoreStore<BeskarFeatureFlagsDbContext>(o => o.PollInterval = TimeSpan.FromMilliseconds(30))
            .AddFlagSet<EfSampleFlags>();

         await using var writerProvider = writerServices.BuildServiceProvider();
         await using var pollerProvider = pollerServices.BuildServiceProvider();

         await using (var db = await writerProvider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync(ct))
         {
            await db.Database.EnsureCreatedAsync(ct);
         }

         var writerStore = writerProvider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
         var pollerStore = pollerProvider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
         var pollerHub = pollerProvider.GetRequiredService<FlagChangeHub>();
         var pollerFlags = pollerProvider.GetRequiredService<EfSampleFlags>();

         await writerStore.InitializeAsync(ct);
         await pollerStore.InitializeAsync(ct);

         var polledTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
         var watcherReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

         var watchTask = Task.Run(async () =>
         {
            watcherReady.TrySetResult();

            await foreach (var evt in pollerHub.WatchAsync(null, ct))
            {
               if (evt.Kind == FlagChangeKind.Reloaded && pollerFlags.Express())
               {
                  polledTcs.TrySetResult();
                  break;
               }
            }
         }, ct);

         await watcherReady.Task;

         while (pollerHub.SubscriberCount == 0)
         {
            await Task.Yield();
         }

         await EfSampleFlags.Ops.SetExpressAsync(writerStore, true, ct: ct);

         await polledTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
         await watchTask;

         await Assert.That(pollerFlags.Express()).IsTrue();
      }
      finally
      {
         SqliteConnection.ClearAllPools();

         if (File.Exists(dbPath))
         {
            File.Delete(dbPath);
         }
      }
   }

   [Test]
   public async Task RemoteMqttSkipModeMissingKeysAndDisposalGuardWorkAsExpected()
   {
      var dbPath = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-edge-{Guid.NewGuid():N}.db");

      try
      {
         var connStr = $"Data Source={dbPath}";

         var services = new ServiceCollection();
         services.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         services.AddBeskarFeatureFlags()
            .UseEfCoreStore<BeskarFeatureFlagsDbContext>(o => o.PersistRemoteMqttUpdates = false);

         await using var provider = services.BuildServiceProvider();

         await using (var db = await provider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync())
         {
            await db.Database.EnsureCreatedAsync();
         }

         var store = provider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
         await store.InitializeAsync();

         await Assert.That(await store.RemoveAsync("nope")).IsFalse();
         await Assert.That(await store.SetKillSwitchAsync("nope", true)).IsNull();
         await Assert.That(await store.SetPercentageRolloutAsync("nope", 50d)).IsNull();
         await Assert.That(await store.FindInDatabaseAsync("nope")).IsNull();

         await store.SetAsync(
            FlagDefinition.CreateBoolean("remote.only", true),
            FlagMutationContext.By("peer", "mqtt push", "mqtt:node-2"));

         await Assert.That(store.TryGet("remote.only", out _)).IsTrue();
         await Assert.That(await store.FindInDatabaseAsync("remote.only")).IsNull();

         store.Dispose();
         await store.DisposeAsync();

         await Assert.That(async () => await store.RefreshFromDatabaseAsync()).Throws<ObjectDisposedException>();
      }
      finally
      {
         SqliteConnection.ClearAllPools();

         if (File.Exists(dbPath))
         {
            File.Delete(dbPath);
         }
      }
   }

   [Test]
   public async Task LocalWriteDoesNotMaskExternalDatabaseChangesOrGlobalKillSwitch()
   {
      var dbPath = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-mask-{Guid.NewGuid():N}.db");

      try
      {
         var connStr = $"Data Source={dbPath}";

         var servicesA = new ServiceCollection();
         servicesA.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         servicesA.AddBeskarFeatureFlags().UseEfCoreStore<BeskarFeatureFlagsDbContext>();

         var servicesB = new ServiceCollection();
         servicesB.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         servicesB.AddBeskarFeatureFlags().UseEfCoreStore<BeskarFeatureFlagsDbContext>();

         await using var providerA = servicesA.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
         await using var providerB = servicesB.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         await using (var db = await providerA.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync())
         {
            await db.Database.EnsureCreatedAsync();
         }

         var storeA = providerA.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
         var storeB = providerB.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();

         await storeA.InitializeAsync();
         await storeB.InitializeAsync();

         await storeA.SetAsync(FlagDefinition.CreateBoolean("payments.v2", true));
         await storeB.RefreshFromDatabaseAsync();

         await storeA.SetAsync(FlagDefinition.CreateBoolean("payments.v2", false));
         await storeA.SetGlobalKillSwitchAsync(true, FlagMutationContext.By("oncall", "Emergency freeze"));

         await storeB.SetAsync(FlagDefinition.CreateValue("ui.banner", FlagValue.FromString("Welcome")));

         var refreshed = await storeB.RefreshFromDatabaseAsync();

         await Assert.That(refreshed).IsTrue();
         await Assert.That(storeB.GetSnapshot().GlobalKillSwitchActive).IsTrue();
         await Assert.That(storeB.TryGet("payments.v2", out var payments) && !payments!.Enabled).IsTrue();
      }
      finally
      {
         SqliteConnection.ClearAllPools();

         if (File.Exists(dbPath))
         {
            File.Delete(dbPath);
         }
      }
   }

   [Test]
   public async Task RemovingFlagInsertedByAnotherNodeDeletesRowAndNotifiesObservers()
   {
      var dbPath = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-remove-{Guid.NewGuid():N}.db");

      try
      {
         var connStr = $"Data Source={dbPath}";
         var observerB = new RecordingEfChangeObserver();

         var servicesA = new ServiceCollection();
         servicesA.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         servicesA.AddBeskarFeatureFlags().UseEfCoreStore<BeskarFeatureFlagsDbContext>();

         var servicesB = new ServiceCollection();
         servicesB.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         servicesB.AddBeskarFeatureFlags()
            .AddChangeObserver(observerB)
            .UseEfCoreStore<BeskarFeatureFlagsDbContext>();

         await using var providerA = servicesA.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
         await using var providerB = servicesB.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         await using (var db = await providerA.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync())
         {
            await db.Database.EnsureCreatedAsync();
         }

         var storeA = providerA.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
         var storeB = providerB.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();

         await storeA.InitializeAsync();
         await storeB.InitializeAsync();

         await storeA.SetAsync(FlagDefinition.CreateBoolean("legacy.feature", true));

         var removed = await storeB.RemoveAsync("legacy.feature", FlagMutationContext.By("admin", "Retire flag"));

         await Assert.That(removed).IsTrue();
         await Assert.That(await storeB.FindInDatabaseAsync("legacy.feature")).IsNull();
         await Assert.That(observerB.Events.Any(static e => e.Kind == FlagChangeKind.Deleted && e.FlagKey == "legacy.feature")).IsTrue();
      }
      finally
      {
         SqliteConnection.ClearAllPools();

         if (File.Exists(dbPath))
         {
            File.Delete(dbPath);
         }
      }
   }

   [Test]
   public async Task EnvironmentOverridesRemainActiveWhenEfCoreStoreIsRegisteredAfterwards()
   {
      var dbPath = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-env-{Guid.NewGuid():N}.db");
      var envPrefix = $"BESKAR_EF_ENV_{Guid.NewGuid():N}_";

      try
      {
         Environment.SetEnvironmentVariable($"{envPrefix}BILLING__ENABLED", "false");
         Environment.SetEnvironmentVariable($"{envPrefix}GLOBAL_KILL_SWITCH", "true");

         var services = new ServiceCollection();
         services.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));
         services.AddBeskarFeatureFlags()
            .UseEnvironmentOverrides(envPrefix)
            .UseEfCoreStore<BeskarFeatureFlagsDbContext>();

         await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         await using (var db = await provider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync())
         {
            await db.Database.EnsureCreatedAsync();
         }

         var store = provider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
         var evaluator = provider.GetRequiredService<IFlagEvaluator>();

         await store.InitializeAsync();
         await store.SetAsync(FlagDefinition.CreateBoolean("billing.enabled", true));

         await Assert.That(evaluator.IsGlobalKillSwitchActive).IsTrue();
         await Assert.That(evaluator.EvaluateBool("billing.enabled").Value).IsFalse();
      }
      finally
      {
         Environment.SetEnvironmentVariable($"{envPrefix}BILLING__ENABLED", null);
         Environment.SetEnvironmentVariable($"{envPrefix}GLOBAL_KILL_SWITCH", null);
         SqliteConnection.ClearAllPools();

         if (File.Exists(dbPath))
         {
            File.Delete(dbPath);
         }
      }
   }

   [Test]
   public async Task CustomTableOptionsAreRespectedAcrossIndependentBeskarFeatureFlagsDbContexts()
   {
      var dbPathA = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-tbl-a-{Guid.NewGuid():N}.db");
      var dbPathB = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-tbl-b-{Guid.NewGuid():N}.db");

      try
      {
         var servicesA = new ServiceCollection();
         servicesA.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite($"Data Source={dbPathA}"));
         servicesA.AddBeskarFeatureFlags().UseEfCoreStore<BeskarFeatureFlagsDbContext>();

         var servicesB = new ServiceCollection();
         servicesB.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite($"Data Source={dbPathB}"));
         servicesB.AddBeskarFeatureFlags()
            .UseEfCoreStore<BeskarFeatureFlagsDbContext>(o =>
            {
               o.FlagsTableName = "tenant_custom_flags";
               o.StateTableName = "tenant_custom_state";
            });

         await using var providerA = servicesA.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
         await using var providerB = servicesB.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         await using var dbA = await providerA.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync();
         await using var dbB = await providerB.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync();

         await Assert.That(dbA.Model.FindEntityType(typeof(FlagRecordEntity))!.GetTableName()).IsEqualTo("beskar_flags");
         await Assert.That(dbB.Model.FindEntityType(typeof(FlagRecordEntity))!.GetTableName()).IsEqualTo("tenant_custom_flags");
         await Assert.That(dbB.Model.FindEntityType(typeof(FlagSystemStateEntity))!.GetTableName()).IsEqualTo("tenant_custom_state");
      }
      finally
      {
         SqliteConnection.ClearAllPools();

         if (File.Exists(dbPathA))
         {
            File.Delete(dbPathA);
         }

         if (File.Exists(dbPathB))
         {
            File.Delete(dbPathB);
         }
      }
   }
}
