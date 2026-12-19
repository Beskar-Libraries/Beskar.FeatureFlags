using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Mqtt.Options;
using Beskar.FeatureFlags.Mqtt.Sync;
using Beskar.Mqtt.Common.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Mqtt.DependencyInjection;

/// <summary>
/// Fluent <see cref="IFlagBuilder"/> extensions for enabling retained MQTT v5.0 cluster synchronization.
/// </summary>
public static class MqttFlagBuilderExtensions
{
   extension(IFlagBuilder builder)
   {
      /// <summary>Registers <see cref="MqttFlagClusterSync"/> using an <see cref="IMqttClient"/> from DI or factory.</summary>
      public IFlagBuilder UseMqttClusterSync(
         IMqttClient client,
         Action<MqttFlagSyncOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(client);

         var options = new MqttFlagSyncOptions();
         configure?.Invoke(options);

         builder.Services.AddSingleton(options);
         builder.Services.AddSingleton(sp =>
         {
            var store = sp.GetRequiredService<IMutableFlagStore>();
            var sync = new MqttFlagClusterSync(client, store, options);

            if (store is IObservableFlagStore observable)
            {
               observable.AddObserver(sync);
            }

            return sync;
         });

         return builder;
      }
   }
}
