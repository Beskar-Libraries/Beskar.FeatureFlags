using Beskar.FeatureFlags.EntityFrameworkCore.Configuration;
using Beskar.FeatureFlags.EntityFrameworkCore.Entities;
using Beskar.FeatureFlags.EntityFrameworkCore.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Context;

/// <summary>
/// Ready-to-use <see cref="DbContext"/> exposing <c>Beskar.FeatureFlags</c> tables.
/// Applications can either use this context directly or call <c>modelBuilder.ApplyBeskarFeatureFlagsConfiguration()</c> in their own <see cref="DbContext"/>.
/// </summary>
public class BeskarFeatureFlagsDbContext : DbContext
{
   private readonly FlagEfCoreOptions? _options;

   /// <summary>Initializes a new <see cref="BeskarFeatureFlagsDbContext"/>.</summary>
   public BeskarFeatureFlagsDbContext(
      DbContextOptions<BeskarFeatureFlagsDbContext> options,
      FlagEfCoreOptions? flagOptions = null)
      : base(options)
   {
      _options = flagOptions;
   }

   internal FlagEfCoreOptions? FlagOptions => _options;

   /// <summary>Persisted feature flag and live configuration records.</summary>
   public DbSet<FlagRecordEntity> Flags => Set<FlagRecordEntity>();

   /// <summary>Global kill-switch and monotonic revision state rows.</summary>
   public DbSet<FlagSystemStateEntity> FlagStates => Set<FlagSystemStateEntity>();

   /// <inheritdoc />
   protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
   {
      base.OnConfiguring(optionsBuilder);
      optionsBuilder.ReplaceService<IModelCacheKeyFactory, FlagModelCacheKeyFactory>();
   }

   /// <inheritdoc />
   protected override void OnModelCreating(ModelBuilder modelBuilder)
   {
      base.OnModelCreating(modelBuilder);
      modelBuilder.ApplyBeskarFeatureFlagsConfiguration(_options);
   }
}
