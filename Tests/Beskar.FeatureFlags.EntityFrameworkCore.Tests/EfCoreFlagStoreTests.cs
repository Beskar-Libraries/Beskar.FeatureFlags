using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Context;
using Beskar.FeatureFlags.EntityFrameworkCore.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Stores;
using Beskar.FeatureFlags.EntityFrameworkCore.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Tests;

public sealed class EfCoreFlagStoreTests
{
   [Test]
   public async Task PersistsAllKindsRulesKillSwitchesAndRefreshesAcrossIndependentNodes()
   {
      var dbPath = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-{Guid.NewGuid():N}.db");

      try
      {
         var connStr = $"Data Source={dbPath}";

         var servicesA = new ServiceCollection();
         servicesA.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         servicesA.AddBeskarFeatureFlags()
            .UseEfCoreStore<BeskarFeatureFlagsDbContext>()
            .AddFlagSet<EfSampleFlags>();

         await using var providerA = servicesA.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         await using (var db = await providerA.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync())
         {
            await db.Database.EnsureCreatedAsync();
         }

         var storeA = providerA.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
         await storeA.InitializeAsync();
         await EfSampleFlags.Catalog.SeedMissingDefaultsAsync(storeA);

         await EfSampleFlags.Ops.SetExpressAsync(storeA, true, FlagMutationContext.By("admin"));
         await EfSampleFlags.Ops.SetFeeRateAsync(storeA, 0.0425m, FlagMutationContext.By("finance"));
         await EfSampleFlags.Ops.SetTimeoutAsync(storeA, TimeSpan.FromSeconds(25), FlagMutationContext.By("sre"));

         var servicesB = new ServiceCollection();
         servicesB.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
         servicesB.AddBeskarFeatureFlags()
            .UseEfCoreStore<BeskarFeatureFlagsDbContext>()
            .AddFlagSet<EfSampleFlags>();

         await using var providerB = servicesB.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         var storeB = providerB.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
         var flagsB = providerB.GetRequiredService<EfSampleFlags>();

         await storeB.InitializeAsync();

         await Assert.That(flagsB.Express()).IsTrue();
         await Assert.That(flagsB.FeeRate()).IsEqualTo(0.0425m);
         await Assert.That(flagsB.Timeout()).IsEqualTo(TimeSpan.FromSeconds(25));

         await Assert.That(await storeB.RefreshFromDatabaseAsync()).IsFalse();

         await EfSampleFlags.Ops.KillExpressAsync(storeA, true, FlagMutationContext.By("oncall", "Incident"));

         await Assert.That(await storeB.RefreshFromDatabaseAsync()).IsTrue();
         var killed = flagsB.EvaluateExpress();
         await Assert.That(killed.Value).IsFalse();
         await Assert.That(killed.Reason).IsEqualTo(FlagEvaluationReason.KillSwitch);

         await storeA.SetGlobalKillSwitchAsync(true, FlagMutationContext.By("ic"));
         await storeB.RefreshFromDatabaseAsync();
         await Assert.That(flagsB.EvaluateFeeRate().Reason).IsEqualTo(FlagEvaluationReason.GlobalKillSwitch);

         await storeA.SetGlobalKillSwitchAsync(false, FlagMutationContext.By("ic"));
         await storeA.RemoveAsync(EfSampleFlags.Keys.Timeout);
         await storeB.RefreshFromDatabaseAsync();

         await Assert.That(storeB.TryGet(EfSampleFlags.Keys.Timeout, out _)).IsFalse();
         await Assert.That((await storeB.LoadAllFromDatabaseAsync()).Count).IsEqualTo(2);
         await Assert.That(await storeB.FindInDatabaseAsync(EfSampleFlags.Keys.FeeRate)).IsNotNull();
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
   public async Task SupportsScopedCustomDbContextUnderValidateScopes()
   {
      var dbPath = Path.Combine(Path.GetTempPath(), $"beskar-ff-custom-{Guid.NewGuid():N}.db");

      try
      {
         var services = new ServiceCollection();
         services.AddDbContext<CustomAppDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));
         services.AddBeskarFeatureFlags()
            .UseEfCoreStore<CustomAppDbContext>(o =>
            {
               o.FlagsTableName = "custom_flags";
               o.StateTableName = "custom_flag_state";
            })
            .AddFlagSet<EfSampleFlags>();

         await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         using (var scope = provider.CreateScope())
         {
            var db = scope.ServiceProvider.GetRequiredService<CustomAppDbContext>();
            await db.Database.EnsureCreatedAsync();
         }

         var store = provider.GetRequiredService<EfCoreFlagStore<CustomAppDbContext>>();
         var flags = provider.GetRequiredService<EfSampleFlags>();

         await store.InitializeAsync();
         await EfSampleFlags.Ops.SetFeeRateAsync(store, 0.12m);

         await Assert.That(flags.FeeRate()).IsEqualTo(0.12m);

         await store.ReplaceAllAsync([FlagDefinition.CreateValue(EfSampleFlags.Keys.FeeRate, FlagValue.FromDecimal(0.33m))]);

         await Assert.That(flags.FeeRate()).IsEqualTo(0.33m);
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
