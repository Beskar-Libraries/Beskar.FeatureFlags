using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.Mqtt.DependencyInjection;
using Beskar.FeatureFlags.Mqtt.Options;
using Beskar.FeatureFlags.Mqtt.Sync;
using Beskar.FeatureFlags.Mqtt.Tests.Helpers;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Mqtt.Tests;

public sealed class MqttDependencyInjectionTests
{
   [Test]
   [Timeout(10000)]
   public async Task UseMqttClusterSyncRegistersAndAttachesObserverWithScopeValidation(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();

      var clientA = await harness.ConnectClientAsync("di-node-a");
      var clientB = await harness.ConnectClientAsync("di-node-b");

      var servicesA = new ServiceCollection();
      servicesA.AddBeskarFeatureFlags()
         .UseMqttClusterSync(clientA, o =>
         {
            o.NodeId = "di-node-a";
            o.Namespace = "di";
            o.HmacSecret = "di-secret";
         });

      await using var providerA = servicesA.BuildServiceProvider(
         new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var syncA = providerA.GetRequiredService<MqttFlagClusterSync>();
      var storeA = providerA.GetRequiredService<IMutableFlagStore>();

      var hubB = new FlagChangeHub();
      var storeB = new InMemoryFlagStore(observers: [hubB], name: "di-node-b");

      await using var syncB = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions
      {
         NodeId = "di-node-b",
         Namespace = "di",
         HmacSecret = "di-secret"
      });

      await syncA.StartAsync(ct);
      await syncB.StartAsync(ct);

      var received = WaitForKeyAsync(hubB, "di.flag", ct);

      await storeA.SetAsync(
         FlagDefinition.CreateBoolean("di.flag", true, @namespace: "di"),
         FlagMutationContext.By("di-admin"),
         ct);

      var change = await received;

      await Assert.That(change.Kind).IsEqualTo(FlagChangeKind.Created);
      await Assert.That(storeB.TryGet("di.flag", out var replicated) && replicated!.Enabled).IsTrue();
   }

   private static async Task<FlagChangeEvent> WaitForKeyAsync(
      FlagChangeHub hub,
      string key,
      CancellationToken ct)
   {
      await foreach (var ev in hub.WatchAsync(key, ct).ConfigureAwait(false))
      {
         return ev;
      }

      throw new InvalidOperationException("Hub completed before receiving expected event.");
   }
}
