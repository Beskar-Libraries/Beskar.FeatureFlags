using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Context;
using Beskar.FeatureFlags.EntityFrameworkCore.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Stores;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Benchmarks;

[ShortRunJob]
[MemoryDiagnoser]
public class EfCoreFeatureFlagsBenchmarks
{
   private string _dbPath = null!;
   private ServiceProvider _provider = null!;
   private EfCoreFlagStore<BeskarFeatureFlagsDbContext> _store = null!;
   private EfBenchFlags _flags = null!;
   private FlagContext _ctx = null!;
   private FlagDefinition _updateDef = null!;

   [GlobalSetup]
   public void Setup()
   {
      _dbPath = Path.Combine(Path.GetTempPath(), $"beskar-ff-ef-bench-{Guid.NewGuid():N}.db");
      var connStr = $"Data Source={_dbPath}";

      var services = new ServiceCollection();
      services.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(connStr));
      services.AddBeskarFeatureFlags()
         .UseEfCoreStore<BeskarFeatureFlagsDbContext>()
         .AddFlagSet<EfBenchFlags>();

      _provider = services.BuildServiceProvider();

      using (var db = _provider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContext())
      {
         db.Database.EnsureCreated();
         db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
      }

      _store = _provider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
      _flags = _provider.GetRequiredService<EfBenchFlags>();
      _ctx = FlagContext.ForUser("u-1", "t-1");

      _store.InitializeAsync().AsTask().GetAwaiter().GetResult();
      EfBenchFlags.Catalog.SeedMissingDefaultsAsync(_store).AsTask().GetAwaiter().GetResult();

      _updateDef = FlagDefinition.CreateValue(EfBenchFlags.Keys.FeeRate, FlagValue.FromDecimal(0.035m), @namespace: "prod");
   }

   [GlobalCleanup]
   public void Cleanup()
   {
      _provider.DisposeAsync().AsTask().GetAwaiter().GetResult();
      SqliteConnection.ClearAllPools();

      if (File.Exists(_dbPath))
      {
         File.Delete(_dbPath);
      }
   }

   [Benchmark]
   public bool HotPathReadCachedZeroDbHits()
      => _flags.Express(_ctx);

   [Benchmark]
   public ValueTask<bool> RefreshFromDatabaseNoOpSingleRow()
      => _store.RefreshFromDatabaseAsync();

   [Benchmark]
   public ValueTask<FlagDefinition?> FindInDatabaseDirectSqlite()
      => _store.FindInDatabaseAsync(EfBenchFlags.Keys.FeeRate);

   [Benchmark]
   public ValueTask<FlagDefinition> SetAsyncSqliteWal()
      => _store.SetAsync(_updateDef, FlagMutationContext.By("bench"));
}
