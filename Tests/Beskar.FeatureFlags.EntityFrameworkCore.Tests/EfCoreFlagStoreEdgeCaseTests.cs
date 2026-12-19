using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Context;
using Beskar.FeatureFlags.EntityFrameworkCore.DependencyInjection;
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
}
