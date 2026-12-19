using System.Globalization;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Context;
using Beskar.FeatureFlags.EntityFrameworkCore.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Stores;
using Beskar.FeatureFlags.Example.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

Console.WriteLine("=== Beskar.FeatureFlags Entity Framework Core Example (SQLite) ===");
Console.WriteLine();

var tempDir = Path.Combine(Path.GetTempPath(), $"beskar-ff-ex-ef-{Guid.NewGuid():N}");
Directory.CreateDirectory(tempDir);
var dbPath = Path.Combine(tempDir, "feature-flags.db");
var connStr = $"Data Source={dbPath}";

try
{
   var adminServices = new ServiceCollection();
   adminServices.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
   adminServices.AddBeskarFeatureFlags()
      .UseEfCoreStore<BeskarFeatureFlagsDbContext>()
      .AddFlagSet<BillingFlags>();

   await using var adminProvider = adminServices.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

   await using (var db = await adminProvider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync())
   {
      await db.Database.EnsureCreatedAsync();
   }

   var adminStore = adminProvider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
   await adminStore.InitializeAsync();
   await BillingFlags.Catalog.SeedMissingDefaultsAsync(adminStore);

   Console.WriteLine($"[1] Admin service seeded & updated flags in SQLite -> {dbPath}");

   await BillingFlags.Ops.SetAreInstantPayoutsEnabledAsync(adminStore, true, FlagMutationContext.By("finance-ops", "Launch instant payouts"));
   await BillingFlags.Ops.SetProcessingFeeRateAsync(adminStore, 0.0195m, FlagMutationContext.By("finance-ops", "Q4 promo rate"));
   await BillingFlags.Ops.SetSettlementTimeoutAsync(adminStore, TimeSpan.FromSeconds(30), FlagMutationContext.By("sre"));

   var workerServices = new ServiceCollection();
   workerServices.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
   workerServices.AddBeskarFeatureFlags()
      .UseEfCoreStore<BeskarFeatureFlagsDbContext>()
      .AddFlagSet<BillingFlags>();

   await using var workerProvider = workerServices.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

   var workerStore = workerProvider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
   var workerFlags = workerProvider.GetRequiredService<BillingFlags>();

   await workerStore.InitializeAsync();

   Console.WriteLine();
   Console.WriteLine($"[2] Independent worker hydrated {workerStore.GetSnapshot().Count} flags (DB rev={workerStore.LastObservedDatabaseVersion}):");
   Console.WriteLine($"    InstantPayouts    : {workerFlags.AreInstantPayoutsEnabled()}");
   Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"    ProcessingFeeRate : {workerFlags.ProcessingFeeRate()}"));
   Console.WriteLine($"    SettlementTimeout : {workerFlags.SettlementTimeout()}");

   var unchanged = await workerStore.RefreshFromDatabaseAsync();
   Console.WriteLine($"    No-op refresh     : Refreshed={unchanged} (single-row revision check)");

   Console.WriteLine();
   Console.WriteLine("[3] Admin engages instant kill switch -> worker refreshes from DB...");

   await BillingFlags.Ops.KillAreInstantPayoutsEnabledAsync(adminStore, true, FlagMutationContext.By("oncall", "Bank rail outage"));

   var refreshed = await workerStore.RefreshFromDatabaseAsync();
   var postKill = workerFlags.EvaluateAreInstantPayoutsEnabled();
   Console.WriteLine($"    Worker refreshed  : Refreshed={refreshed}, DB rev={workerStore.LastObservedDatabaseVersion}");
   Console.WriteLine($"    InstantPayouts    : Value={postKill.Value}, Reason={postKill.Reason}, IsKillSwitch={postKill.IsKillSwitch}");

   var allRows = await workerStore.LoadAllFromDatabaseAsync();
   Console.WriteLine($"    Direct DB query   : {allRows.Count} rows persisted in SQLite");
}
finally
{
   SqliteConnection.ClearAllPools();

   if (Directory.Exists(tempDir))
   {
      Directory.Delete(tempDir, recursive: true);
   }
}
