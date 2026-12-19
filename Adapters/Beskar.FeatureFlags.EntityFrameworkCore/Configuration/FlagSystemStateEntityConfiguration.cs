using Beskar.FeatureFlags.EntityFrameworkCore.Entities;
using Beskar.FeatureFlags.EntityFrameworkCore.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Configuration;

/// <summary>
/// Entity Framework Core configuration for <see cref="FlagSystemStateEntity"/>.
/// </summary>
public sealed class FlagSystemStateEntityConfiguration : IEntityTypeConfiguration<FlagSystemStateEntity>
{
   private readonly FlagEfCoreOptions _options;

   /// <summary>Initializes a new <see cref="FlagSystemStateEntityConfiguration"/>.</summary>
   public FlagSystemStateEntityConfiguration(FlagEfCoreOptions? options = null)
   {
      _options = options ?? new FlagEfCoreOptions();
   }

   /// <inheritdoc />
   public void Configure(EntityTypeBuilder<FlagSystemStateEntity> builder)
   {
      ArgumentNullException.ThrowIfNull(builder);

      builder.ToTable(_options.StateTableName, _options.Schema);

      builder.HasKey(static x => x.Id);

      builder.Property(static x => x.Id)
         .HasMaxLength(64)
         .IsRequired();

      builder.Property(static x => x.GlobalKillSwitchActive)
         .IsRequired();

      builder.Property(static x => x.StateVersion)
         .IsConcurrencyToken()
         .IsRequired();

      builder.Property(static x => x.UpdatedAtUtc)
         .IsRequired();

      builder.Property(static x => x.UpdatedBy)
         .HasMaxLength(256);
   }
}
