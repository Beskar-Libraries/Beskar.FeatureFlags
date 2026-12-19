using System.Buffers;
using System.Text;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Mqtt.Options;
using Beskar.FeatureFlags.Mqtt.Server;
using Beskar.FeatureFlags.Mqtt.Sync;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Beskar.FeatureFlags.Mqtt.Tests.Helpers;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Protocol.Enums;

namespace Beskar.FeatureFlags.Mqtt.Tests;

public sealed class MqttFlagClusterSyncTests
{
   [Test]
   [Timeout(10000)]
   public async Task ReplicatesUpdatesKillSwitchesGlobalKillDeletionsAndHydratesLateJoiners(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();

      var clientA = await harness.ConnectClientAsync("node-a");
      var clientB = await harness.ConnectClientAsync("node-b");

      var storeA = new InMemoryFlagStore(name: "node-a");
      var hubB = new FlagChangeHub();
      var storeB = new InMemoryFlagStore(observers: [hubB], name: "node-b");

      await using var syncA = new MqttFlagClusterSync(clientA, storeA, new MqttFlagSyncOptions
      {
         NodeId = "node-a",
         Namespace = "prod",
         HmacSecret = "cluster-hmac-secret"
      });

      await using var syncB = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions
      {
         NodeId = "node-b",
         Namespace = "prod",
         HmacSecret = "cluster-hmac-secret"
      });

      storeA.AddObserver(syncA);
      storeB.AddObserver(syncB);

      await syncA.StartAsync(ct);
      await syncB.StartAsync(ct);

      var evalB = new FlagEvaluator(storeB);

      var waitCreate = WaitForChangeAsync(hubB, "checkout.fast", FlagChangeKind.Created, ct);

      await storeA.SetAsync(
         FlagDefinition.CreateValue("checkout.fast", FlagValue.FromTimeSpan(TimeSpan.FromSeconds(7)), @namespace: "prod"),
         FlagMutationContext.By("release-bot", "Set timeout"),
         ct);

      await waitCreate;

      await Assert.That(evalB.EvaluateTimeSpan("checkout.fast").Value).IsEqualTo(TimeSpan.FromSeconds(7));

      var waitKill = WaitForChangeAsync(hubB, "checkout.fast", FlagChangeKind.Updated, ct);
      await storeA.SetKillSwitchAsync("checkout.fast", true, FlagValue.FromTimeSpan(TimeSpan.FromSeconds(2)), FlagMutationContext.By("sre"), ct);
      await waitKill;

      var killedOnB = evalB.EvaluateTimeSpan("checkout.fast");
      await Assert.That(killedOnB.Value).IsEqualTo(TimeSpan.FromSeconds(2));
      await Assert.That(killedOnB.Reason).IsEqualTo(FlagEvaluationReason.KillSwitch);

      var clientC = await harness.ConnectClientAsync("node-c");
      var hubC = new FlagChangeHub();
      var storeC = new InMemoryFlagStore(observers: [hubC], name: "node-c");

      await using var syncC = new MqttFlagClusterSync(clientC, storeC, new MqttFlagSyncOptions
      {
         NodeId = "node-c",
         Namespace = "prod",
         HmacSecret = "cluster-hmac-secret"
      });

      var waitHydrateC = WaitForChangeAsync(hubC, "checkout.fast", FlagChangeKind.Created, ct);
      await syncC.StartAsync(ct);
      await waitHydrateC;

      await Assert.That(new FlagEvaluator(storeC).EvaluateTimeSpan("checkout.fast").Reason).IsEqualTo(FlagEvaluationReason.KillSwitch);

      var waitGlobalKill = WaitForChangeAsync(hubB, "*", FlagChangeKind.GlobalKillSwitchToggled, ct);
      await storeA.SetGlobalKillSwitchAsync(true, FlagMutationContext.By("ic"), ct);
      await waitGlobalKill;

      await Assert.That(evalB.IsGlobalKillSwitchActive).IsTrue();

      var waitDelete = WaitForChangeAsync(hubB, "checkout.fast", FlagChangeKind.Deleted, ct);
      await storeA.RemoveAsync("checkout.fast", FlagMutationContext.By("cleanup"), ct);
      await waitDelete;

      await Assert.That(storeB.TryGet("checkout.fast", out _)).IsFalse();
   }

   [Test]
   [Timeout(10000)]
   public async Task BrokerGovernanceBlocksUnsignedAndForgedPublishesOverTcp(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartTcpAsync();

      const string secret = "broker-hmac-secret";
      using var governance = new MqttFlagServerGovernance(harness.Server, secret);

      var legitClient = await harness.ConnectClientAsync("legit");
      var attackerClient = await harness.ConnectClientAsync("attacker");

      var store = new InMemoryFlagStore();
      await using var sync = new MqttFlagClusterSync(legitClient, store, new MqttFlagSyncOptions
      {
         NodeId = "legit",
         Namespace = "sec",
         HmacSecret = secret
      });

      store.AddObserver(sync);
      await sync.StartAsync(ct);

      var forgedPayload = Encoding.UTF8.GetBytes("""{"key":"auth.bypass","namespace":"sec","valueKind":"Boolean","enabled":true,"fallthroughValue":{"k":"Boolean","v":true},"version":99}""");
      var unsignedPub = new PublishOptions(64)
      {
         TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/flags/sec/flag/auth.bypass"),
         Payload = new ReadOnlySequence<byte>(forgedPayload),
         QualityOfService = QualityOfServiceType.AtLeastOnce,
         Retain = true
      };

      var forgedAck = await attackerClient.PublishAsync(unsignedPub, ct);

      await Assert.That(forgedAck.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);
      await Assert.That(governance.TotalBlocked).IsEqualTo(1);
      await Assert.That(store.TryGet("auth.bypass", out _)).IsFalse();

      await store.SetAsync(FlagDefinition.CreateBoolean("auth.mfa", true, @namespace: "sec"), ct: ct);

      await Assert.That(governance.TotalAllowed).IsEqualTo(1);
   }

   private static async Task WaitForChangeAsync(
      FlagChangeHub hub,
      string expectedKey,
      FlagChangeKind expectedKind,
      CancellationToken ct)
   {
      using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
      cts.CancelAfter(TimeSpan.FromSeconds(5));

      await foreach (var change in hub.WatchAsync(expectedKey, cts.Token))
      {
         if (change.Kind == expectedKind)
         {
            return;
         }
      }
   }
}
