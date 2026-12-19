using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Context;
using Beskar.FeatureFlags.EntityFrameworkCore.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Entities;
using Beskar.FeatureFlags.EntityFrameworkCore.Stores;
using Beskar.FeatureFlags.Evaluation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Tests;

public sealed class EfCorePersistenceDeepTests
{
   [Test]
   public async Task PersistRemoteMqttUpdatesTrueWritesRemoteMutationsAndReplaceAllSyncsDiff()
   {
      var dbPath = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-deep-{Guid.NewGuid():N}.db");

      try
      {
         var connStr = $"Data Source={dbPath}";

         var services = new ServiceCollection();
         services.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         services.AddBeskarFeatureFlags()
            .UseEfCoreStore<BeskarFeatureFlagsDbContext>(o => o.PersistRemoteMqttUpdates = true);

         await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         await using (var db = await provider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync())
         {
            await db.Database.EnsureCreatedAsync();
         }

         var store = provider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
         await store.InitializeAsync();

         await store.SetAsync(
            FlagDefinition.CreateBoolean("mqtt.persisted", true),
            FlagMutationContext.By("peer", "from cluster", "mqtt:node-9"));

         await store.SetAsync(FlagDefinition.CreateValue("to.remove", FlagValue.FromInt32(1)));

         await Assert.That(await store.FindInDatabaseAsync("mqtt.persisted")).IsNotNull();

         await store.ReplaceAllAsync(
            [
               FlagDefinition.CreateBoolean("mqtt.persisted", false),
               FlagDefinition.CreateValue("brand.new", FlagValue.FromJson("{\"k\":1}"))
            ],
            globalKillSwitchActive: true,
            mutation: FlagMutationContext.By("ops", "Full sync"));

         var all = await store.LoadAllFromDatabaseAsync();
         await Assert.That(all.Count).IsEqualTo(2);
         await Assert.That(await store.FindInDatabaseAsync("to.remove")).IsNull();
         await Assert.That(await store.FindInDatabaseAsync("brand.new")).IsNotNull();
         await Assert.That(store.GetSnapshot().GlobalKillSwitchActive).IsTrue();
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
   public async Task CorruptRowInDatabaseIsSkippedGracefullyAndModelMetadataIsConfigured()
   {
      var dbPath = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-corrupt-{Guid.NewGuid():N}.db");

      try
      {
         var connStr = $"Data Source={dbPath}";

         var services = new ServiceCollection();
         services.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         services.AddBeskarFeatureFlags().UseEfCoreStore<BeskarFeatureFlagsDbContext>();

         await using var provider = services.BuildServiceProvider();

         var factory = provider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>();

         await using (var db = await factory.CreateDbContextAsync())
         {
            await db.Database.EnsureCreatedAsync();

            var entityType = db.Model.FindEntityType(typeof(FlagRecordEntity))!;
            await Assert.That(entityType.GetTableName()).IsEqualTo("beskar_flags");
            await Assert.That(entityType.FindProperty(nameof(FlagRecordEntity.Version))!.IsConcurrencyToken).IsTrue();

            db.Flags.Add(new FlagRecordEntity
            {
               Key = "corrupt.row",
               Namespace = "default",
               ValueKind = "Boolean",
               Enabled = true,
               KillSwitchActive = false,
               FallthroughValueText = "true",
               DefinitionJson = "{not-valid-json",
               Version = 1,
               UpdatedAtUtc = DateTimeOffset.UtcNow
            });

            await db.SaveChangesAsync();
         }

         var store = provider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
         await store.InitializeAsync();
         await store.SetAsync(FlagDefinition.CreateBoolean("healthy.row", true));

         var all = await store.LoadAllFromDatabaseAsync();
         await Assert.That(all.Count).IsEqualTo(1);
         await Assert.That(all[0].Key).IsEqualTo("healthy.row");
         await Assert.That(new FlagEvaluator(store).EvaluateBool("healthy.row").Value).IsTrue();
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
