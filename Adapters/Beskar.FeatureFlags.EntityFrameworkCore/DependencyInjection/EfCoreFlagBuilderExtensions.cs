using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Options;
using Beskar.FeatureFlags.EntityFrameworkCore.Stores;
using Beskar.FeatureFlags.Observability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.FeatureFlags.EntityFrameworkCore.DependencyInjection;

/// <summary>
/// Fluent <see cref="IFlagBuilder"/> extensions for persisting feature flags and live configuration in Entity Framework Core.
/// </summary>
public static class EfCoreFlagBuilderExtensions
{
   extension(IFlagBuilder builder)
   {
      /// <summary>
      /// Replaces the backing store with <see cref="EfCoreFlagStore{TContext}"/>, supporting both <see cref="IDbContextFactory{TContext}"/>
      /// and standard scoped <see cref="DbContext"/> registrations safely under <c>ValidateScopes = true</c>.
      /// </summary>
      public IFlagBuilder UseEfCoreStore<TContext>(Action<FlagEfCoreOptions>? configure = null)
         where TContext : DbContext
      {
         ArgumentNullException.ThrowIfNull(builder);

         var options = new FlagEfCoreOptions();
         configure?.Invoke(options);

         builder.Services.Replace(ServiceDescriptor.Singleton(options));

         builder.Services.Replace(ServiceDescriptor.Singleton(sp =>
         {
            var observers = sp.GetServices<IFlagChangeObserver>();
            var timeProvider = sp.GetRequiredService<TimeProvider>();
            var metrics = sp.GetService<FlagMetrics>();
            var factory = sp.GetService<IDbContextFactory<TContext>>();

            if (factory is not null)
            {
               return new EfCoreFlagStore<TContext>(factory, options, observers, timeProvider, metrics);
            }

            var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
            return new EfCoreFlagStore<TContext>(scopeFactory, options, observers, timeProvider, metrics);
         }));

         builder.Services.Replace(ServiceDescriptor.Singleton<IObservableFlagStore>(
            static sp => sp.GetRequiredService<EfCoreFlagStore<TContext>>()));

         builder.Services.Replace(ServiceDescriptor.Singleton<IMutableFlagStore>(
            static sp => sp.GetRequiredService<EfCoreFlagStore<TContext>>()));

         builder.Services.Replace(ServiceDescriptor.Singleton<IFlagStore>(
            FlagServiceCollectionExtensions.ResolveEffectiveFlagStore));

         return builder;
      }
   }
}
