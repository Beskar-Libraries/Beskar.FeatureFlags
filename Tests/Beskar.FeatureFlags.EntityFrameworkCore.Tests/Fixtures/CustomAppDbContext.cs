using Beskar.FeatureFlags.EntityFrameworkCore.Configuration;
using Beskar.FeatureFlags.EntityFrameworkCore.Options;
using Microsoft.EntityFrameworkCore;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Tests.Fixtures;

public sealed class CustomAppDbContext : DbContext
{
   public CustomAppDbContext(DbContextOptions<CustomAppDbContext> options)
      : base(options)
   {
   }

   protected override void OnModelCreating(ModelBuilder modelBuilder)
   {
      base.OnModelCreating(modelBuilder);

      modelBuilder.ApplyBeskarFeatureFlagsConfiguration(new FlagEfCoreOptions
      {
         FlagsTableName = "custom_flags",
         StateTableName = "custom_flag_state"
      });
   }
}
