using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Context;
using Beskar.FeatureFlags.EntityFrameworkCore.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Options;
using Beskar.FeatureFlags.EntityFrameworkCore.Stores;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Tests.Fixtures;

internal sealed class InMemorySqliteDatabase : IAsyncDisposable
{
   private readonly SqliteConnection _connection;

   private InMemorySqliteDatabase(SqliteConnection connection)
   {
      _connection = connection;
   }

   public static async Task<InMemorySqliteDatabase> CreateAsync(Action<FlagEfCoreOptions>? configure = null)
   {
      var connection = new SqliteConnection("Data Source=:memory:");
      await connection.OpenAsync();

      var db = new InMemorySqliteDatabase(connection);

      await using var provider = db.BuildProvider(configure);
      await using var ctx = await provider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync();
      await ctx.Database.EnsureCreatedAsync();

      return db;
   }

   public ServiceProvider BuildProvider(
      Action<FlagEfCoreOptions>? configure = null,
      Action<IServiceCollection>? configureServices = null)
   {
      var services = new ServiceCollection();
      services.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(_connection));

      var builder = services.AddBeskarFeatureFlags();
      builder.UseEfCoreStore<BeskarFeatureFlagsDbContext>(configure);

      configureServices?.Invoke(services);

      return services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateScopes = true,
         ValidateOnBuild = true
      });
   }

   public ServiceProvider BuildScopedProvider(
      Action<FlagEfCoreOptions>? configure = null,
      Action<IServiceCollection>? configureServices = null)
   {
      var services = new ServiceCollection();
      services.AddDbContext<BeskarFeatureFlagsDbContext>(o => o.UseSqlite(_connection));

      var builder = services.AddBeskarFeatureFlags();
      builder.UseEfCoreStore<BeskarFeatureFlagsDbContext>(configure);

      configureServices?.Invoke(services);

      return services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateScopes = true,
         ValidateOnBuild = true
      });
   }

   public EfCoreFlagStore<BeskarFeatureFlagsDbContext> GetStore(ServiceProvider provider)
      => provider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();

   public ValueTask DisposeAsync()
      => _connection.DisposeAsync();
}
