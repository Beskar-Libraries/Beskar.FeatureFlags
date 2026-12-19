using System.Diagnostics.CodeAnalysis;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.FeatureFlags.DependencyInjection;

/// <summary>
/// Fluent configuration extensions for <see cref="IFlagBuilder"/>.
/// </summary>
public static class FlagBuilderExtensions
{
   extension(IFlagBuilder builder)
   {
      /// <summary>Replaces the backing store with a <see cref="JsonFileFlagStore"/> for single-binary persistence and hot reload.</summary>
      public IFlagBuilder UseJsonFileStore(string filePath, Action<JsonFileFlagStoreOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

         var options = new JsonFileFlagStoreOptions { FilePath = filePath };
         configure?.Invoke(options);

         return builder.UseJsonFileStore(options);
      }

      /// <summary>Replaces the backing store with a <see cref="JsonFileFlagStore"/> configured with <paramref name="options"/>.</summary>
      public IFlagBuilder UseJsonFileStore(JsonFileFlagStoreOptions options)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(options);

         builder.Services.Replace(ServiceDescriptor.Singleton<JsonFileFlagStore>(sp => new JsonFileFlagStore(
            options,
            sp.GetServices<IFlagChangeObserver>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<FlagMetrics>())));

         builder.Services.Replace(ServiceDescriptor.Singleton<IObservableFlagStore>(static sp => sp.GetRequiredService<JsonFileFlagStore>()));
         builder.Services.Replace(ServiceDescriptor.Singleton<IMutableFlagStore>(static sp => sp.GetRequiredService<JsonFileFlagStore>()));
         builder.Services.Replace(ServiceDescriptor.Singleton<IFlagStore>(static sp => sp.GetRequiredService<IMutableFlagStore>()));

         return builder;
      }

      /// <summary>Adds an environment-variable override layer taking precedence over the mutable store.</summary>
      public IFlagBuilder UseEnvironmentOverrides(string prefix = EnvironmentVariableFlagStore.DefaultPrefix)
      {
         ArgumentNullException.ThrowIfNull(builder);

         builder.Services.Replace(ServiceDescriptor.Singleton<EnvironmentVariableFlagStore>(sp =>
            new EnvironmentVariableFlagStore(prefix, sp.GetRequiredService<TimeProvider>())));

         builder.Services.Replace(ServiceDescriptor.Singleton<IFlagStore>(static sp => new CompositeFlagStore(
            [
               sp.GetRequiredService<EnvironmentVariableFlagStore>(),
               sp.GetRequiredService<IMutableFlagStore>()
            ],
            sp.GetRequiredService<TimeProvider>(),
            name: "env+mutable")));

         return builder;
      }

      /// <summary>Replaces the deterministic rollout bucketer with a custom <typeparamref name="TBucketer"/>.</summary>
      public IFlagBuilder UseBucketer<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TBucketer>()
         where TBucketer : class, IFlagBucketer
      {
         ArgumentNullException.ThrowIfNull(builder);
         builder.Services.Replace(ServiceDescriptor.Singleton<IFlagBucketer, TBucketer>());
         return builder;
      }

      /// <summary>Replaces the deterministic rollout bucketer with a specific instance.</summary>
      public IFlagBuilder UseBucketer(IFlagBucketer bucketer)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(bucketer);

         builder.Services.Replace(ServiceDescriptor.Singleton(bucketer));
         return builder;
      }

      /// <summary>Replaces the <see cref="TimeProvider"/> used for schedule windows and audit timestamps.</summary>
      public IFlagBuilder UseTimeProvider(TimeProvider timeProvider)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(timeProvider);

         builder.Services.Replace(ServiceDescriptor.Singleton(timeProvider));
         return builder;
      }

      /// <summary>Registers a source-generated strongly-typed <c>[FlagSet]</c> and its compile-time catalog without reflection.</summary>
      public IFlagBuilder AddFlagSet<TFlagSet>()
         where TFlagSet : class, IFlagSet<TFlagSet>
      {
         ArgumentNullException.ThrowIfNull(builder);

         builder.Services.AddSingleton(TFlagSet.Catalog);
         builder.Services.TryAddSingleton(static sp => TFlagSet.Create(sp.GetRequiredService<IFlagEvaluator>()));

         return builder;
      }

      /// <summary>Registers a custom <see cref="IFlagContextEnricher"/> invoked before every evaluation.</summary>
      public IFlagBuilder AddContextEnricher<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TEnricher>()
         where TEnricher : class, IFlagContextEnricher
      {
         ArgumentNullException.ThrowIfNull(builder);
         builder.Services.AddSingleton<IFlagContextEnricher, TEnricher>();
         return builder;
      }

      /// <summary>Registers a custom <see cref="IFlagContextEnricher"/> instance.</summary>
      public IFlagBuilder AddContextEnricher(IFlagContextEnricher enricher)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(enricher);

         builder.Services.AddSingleton(enricher);
         return builder;
      }

      /// <summary>Registers an <see cref="IFlagChangeObserver"/> notified after every store mutation.</summary>
      public IFlagBuilder AddChangeObserver<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TObserver>()
         where TObserver : class, IFlagChangeObserver
      {
         ArgumentNullException.ThrowIfNull(builder);
         builder.Services.AddSingleton<IFlagChangeObserver, TObserver>();
         return builder;
      }

      /// <summary>Registers an <see cref="IFlagChangeObserver"/> instance.</summary>
      public IFlagBuilder AddChangeObserver(IFlagChangeObserver observer)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(observer);

         builder.Services.AddSingleton(observer);
         return builder;
      }
   }
}
