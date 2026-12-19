using Beskar.FeatureFlags.EntityFrameworkCore.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Configuration;

internal sealed class FlagModelCacheKeyFactory : IModelCacheKeyFactory
{
   public object Create(DbContext context, bool designTime)
   {
      if (context is BeskarFeatureFlagsDbContext flagContext)
      {
         var options = flagContext.FlagOptions;

         return (
            context.GetType(),
            designTime,
            options?.Schema,
            options?.FlagsTableName ?? "beskar_flags",
            options?.StateTableName ?? "beskar_flag_state");
      }

      return (context.GetType(), designTime);
   }
}
