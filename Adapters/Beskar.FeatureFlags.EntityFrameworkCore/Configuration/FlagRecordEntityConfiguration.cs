using Beskar.FeatureFlags.EntityFrameworkCore.Entities;
using Beskar.FeatureFlags.EntityFrameworkCore.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Configuration;

/// <summary>
/// Entity Framework Core configuration for <see cref="FlagRecordEntity"/>.
/// </summary>
public sealed class FlagRecordEntityConfiguration : IEntityTypeConfiguration<FlagRecordEntity>
{
   private readonly FlagEfCoreOptions _options;

   /// <summary>Initializes a new <see cref="FlagRecordEntityConfiguration"/>.</summary>
   public FlagRecordEntityConfiguration(FlagEfCoreOptions? options = null)
   {
      _options = options ?? new FlagEfCoreOptions();
   }

   /// <inheritdoc />
   public void Configure(EntityTypeBuilder<FlagRecordEntity> builder)
   {
      ArgumentNullException.ThrowIfNull(builder);

      builder.ToTable(_options.FlagsTableName, _options.Schema);

      builder.HasKey(static x => x.Key);

      builder.Property(static x => x.Key)
         .HasMaxLength(256)
         .IsRequired();

      builder.Property(static x => x.Namespace)
         .HasMaxLength(128)
         .IsRequired();

      builder.Property(static x => x.ValueKind)
         .HasMaxLength(32)
         .IsRequired();

      builder.Property(static x => x.Enabled)
         .IsRequired();

      builder.Property(static x => x.KillSwitchActive)
         .IsRequired();

      builder.Property(static x => x.FallthroughValueText)
         .HasMaxLength(1024)
         .IsRequired();

      builder.Property(static x => x.DefinitionJson)
         .IsRequired();

      builder.Property(static x => x.Description)
         .HasMaxLength(1024);

      builder.Property(static x => x.Version)
         .IsConcurrencyToken()
         .IsRequired();

      builder.Property(static x => x.UpdatedAtUtc)
         .IsRequired();

      builder.Property(static x => x.UpdatedBy)
         .HasMaxLength(256);

      builder.HasIndex(static x => x.Namespace);

      builder.HasIndex(static x => x.UpdatedAtUtc);
   }
}
