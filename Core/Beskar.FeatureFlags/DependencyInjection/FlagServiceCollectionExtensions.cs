using Beskar.FeatureFlags.Bucketing;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.FeatureFlags.DependencyInjection;

/// <summary>
/// Dependency injection registration extensions for <c>Beskar.FeatureFlags</c>.
/// </summary>
public static class FlagServiceCollectionExtensions
{
   private static readonly Func<IServiceProvider, object> HubObserverFactory =
      static sp => sp.GetRequiredService<FlagChangeHub>();

   extension(IServiceCollection services)
   {
      /// <summary>Registers <c>Beskar.FeatureFlags</c> core services and returns a fluent <see cref="IFlagBuilder"/>.</summary>
      public IFlagBuilder AddBeskarFeatureFlags(Action<FlagOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(services);

         var options = new FlagOptions();
         configure?.Invoke(options);

         services.TryAddSingleton(options);
         services.TryAddSingleton(TimeProvider.System);

         if (options.EnableMetrics)
         {
            services.TryAddSingleton<FlagMetrics>();
         }

         services.TryAddSingleton<FlagChangeHub>();
         services.TryAddSingleton<IFlagChangeStream>(static sp => sp.GetRequiredService<FlagChangeHub>());

         var hasHubObserver = false;

         for (var i = 0; i < services.Count; i++)
         {
            if (services[i].ServiceType == typeof(IFlagChangeObserver)
               && ReferenceEquals(services[i].ImplementationFactory, HubObserverFactory))
            {
               hasHubObserver = true;
               break;
            }
         }

         if (!hasHubObserver)
         {
            services.Add(new ServiceDescriptor(typeof(IFlagChangeObserver), HubObserverFactory, ServiceLifetime.Singleton));
         }

         services.TryAddSingleton<IFlagBucketer>(sp =>
         {
            var opts = sp.GetRequiredService<FlagOptions>();
            return opts.BucketerAlgorithm == FlagRolloutAlgorithm.Fnv1a32
               ? Fnv1aFlagBucketer.Shared
               : MurmurFnvFlagBucketer.Shared;
         });

         services.TryAddSingleton<InMemoryFlagStore>(static sp => new InMemoryFlagStore(
            sp.GetServices<IFlagChangeObserver>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<FlagMetrics>()));

         services.TryAddSingleton<IObservableFlagStore>(static sp => sp.GetRequiredService<InMemoryFlagStore>());
         services.TryAddSingleton<IMutableFlagStore>(static sp => sp.GetRequiredService<InMemoryFlagStore>());
         services.TryAddSingleton<IFlagStore>(ResolveEffectiveFlagStore);

         services.TryAddSingleton<IFlagEvaluator>(static sp => new FlagEvaluator(
            sp.GetRequiredService<IFlagStore>(),
            sp.GetRequiredService<IFlagBucketer>(),
            sp.GetServices<IFlagContextEnricher>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<FlagMetrics>()));

         return new FlagBuilder(services);
      }
   }

   internal static IFlagStore ResolveEffectiveFlagStore(IServiceProvider sp)
   {
      var mutable = sp.GetRequiredService<IMutableFlagStore>();
      var envStore = sp.GetService<EnvironmentVariableFlagStore>();

      return envStore is not null
         ? new CompositeFlagStore([envStore, mutable], sp.GetRequiredService<TimeProvider>(), name: "env+mutable")
         : mutable;
   }
}
