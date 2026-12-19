using Beskar.FeatureFlags.EntityFrameworkCore.Options;
using Microsoft.EntityFrameworkCore;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Configuration;

/// <summary>
/// <see cref="ModelBuilder"/> extension members for applying <c>Beskar.FeatureFlags</c> entity configurations to any application <see cref="DbContext"/>.
/// </summary>
public static class FlagModelBuilderExtensions
{
   extension(ModelBuilder modelBuilder)
   {
      /// <summary>Applies <c>Beskar.FeatureFlags</c> entity configurations to <paramref name="modelBuilder"/>.</summary>
      public ModelBuilder ApplyBeskarFeatureFlagsConfiguration(FlagEfCoreOptions? options = null)
      {
         ArgumentNullException.ThrowIfNull(modelBuilder);

         var resolved = options ?? new FlagEfCoreOptions();

         modelBuilder.ApplyConfiguration(new FlagRecordEntityConfiguration(resolved));
         modelBuilder.ApplyConfiguration(new FlagSystemStateEntityConfiguration(resolved));

         return modelBuilder;
      }
   }
}
