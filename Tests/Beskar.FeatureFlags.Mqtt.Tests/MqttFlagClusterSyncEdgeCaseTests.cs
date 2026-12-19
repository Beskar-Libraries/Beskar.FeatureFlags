using System.Buffers;
using System.Text;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Mqtt.DependencyInjection;
using Beskar.FeatureFlags.Mqtt.Options;
using Beskar.FeatureFlags.Mqtt.Security;
using Beskar.FeatureFlags.Mqtt.Sync;
using Beskar.FeatureFlags.Mqtt.Tests.Helpers;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Serialization;
using Beskar.FeatureFlags.Stores;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Protocol.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Mqtt.Tests;

public sealed class MqttFlagClusterSyncEdgeCaseTests
{
   [Test]
   public async Task ConstructorRejectsInvalidTopicNamespaceAndNodeOptions()
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var client = await harness.ConnectClientAsync("bad-opts");
      var store = new InMemoryFlagStore();

      await Assert.That(() => new MqttFlagClusterSync(client, store, new MqttFlagSyncOptions { TopicPrefix = "   " })).Throws<ArgumentException>();
      await Assert.That(() => new MqttFlagClusterSync(client, store, new MqttFlagSyncOptions { TopicPrefix = "///" })).Throws<ArgumentException>();
      await Assert.That(() => new MqttFlagClusterSync(client, store, new MqttFlagSyncOptions { Namespace = "" })).Throws<ArgumentException>();
      await Assert.That(() => new MqttFlagClusterSync(client, store, new MqttFlagSyncOptions { NodeId = " " })).Throws<ArgumentException>();
   }

   [Test]
   [Timeout(10000)]
   public async Task ClientRejectsMissingInvalidDuplicateSignaturesAndMalformedPayloads(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var receiverClient = await harness.ConnectClientAsync("recv-node");
      var senderClient = await harness.ConnectClientAsync("sender-node");

      const string secret = "client-verify-secret";
      var keyBytes = Encoding.UTF8.GetBytes(secret);
      var rejectedReasons = new List<string>();
      var rejectedGate = new SemaphoreSlim(0);

      var store = new InMemoryFlagStore();
      await using var sync = new MqttFlagClusterSync(receiverClient, store, new MqttFlagSyncOptions
      {
         NodeId = "recv-node",
         Namespace = "sec",
         HmacSecret = secret,
         OnRejectedMessage = (_, reason) =>
         {
            lock (rejectedReasons)
            {
               rejectedReasons.Add(reason);
            }

            rejectedGate.Release();
         }
      });

      await sync.StartAsync(ct);

      var topic = "beskar/flags/sec/flag/secret.flag";
      var topicUtf8 = Encoding.UTF8.GetBytes(topic);
      var payload = FlagJsonCodec.SerializeDefinition(FlagDefinition.CreateBoolean("secret.flag", true, @namespace: "sec"));

      var missingSig = new PublishOptions(64)
      {
         TopicUtf8Bytes = topicUtf8,
         Payload = new ReadOnlySequence<byte>(payload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      missingSig.UserProperties.Add("flag.node"u8, "other-node"u8);

      await senderClient.PublishAsync(missingSig, ct);
      await rejectedGate.WaitAsync(TimeSpan.FromSeconds(5), ct);

      var badSig = new PublishOptions(128)
      {
         TopicUtf8Bytes = topicUtf8,
         Payload = new ReadOnlySequence<byte>(payload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      badSig.UserProperties.Add("flag.node"u8, "other-node"u8);
      badSig.UserProperties.Add("x-beskar-signature"u8, Encoding.UTF8.GetBytes("sha256=" + new string('0', 64)));

      await senderClient.PublishAsync(badSig, ct);
      await rejectedGate.WaitAsync(TimeSpan.FromSeconds(5), ct);

      var validSig = new byte[MqttFlagSignature.SignatureUtf8Length];
      MqttFlagSignature.WriteSignatureUtf8(topicUtf8, payload, keyBytes, validSig);

      var dupSig = new PublishOptions(256)
      {
         TopicUtf8Bytes = topicUtf8,
         Payload = new ReadOnlySequence<byte>(payload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      dupSig.UserProperties.Add("flag.node"u8, "other-node"u8);
      dupSig.UserProperties.Add("x-beskar-signature"u8, validSig);
      dupSig.UserProperties.Add("x-beskar-signature"u8, validSig);

      await senderClient.PublishAsync(dupSig, ct);
      await rejectedGate.WaitAsync(TimeSpan.FromSeconds(5), ct);

      var badJson = Encoding.UTF8.GetBytes("{not-json");
      var badJsonSig = new byte[MqttFlagSignature.SignatureUtf8Length];
      MqttFlagSignature.WriteSignatureUtf8(topicUtf8, badJson, keyBytes, badJsonSig);

      var malformedPub = new PublishOptions(128)
      {
         TopicUtf8Bytes = topicUtf8,
         Payload = new ReadOnlySequence<byte>(badJson),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      malformedPub.UserProperties.Add("flag.node"u8, "other-node"u8);
      malformedPub.UserProperties.Add("x-beskar-signature"u8, badJsonSig);

      await senderClient.PublishAsync(malformedPub, ct);
      await rejectedGate.WaitAsync(TimeSpan.FromSeconds(5), ct);

      await Assert.That(sync.TotalRejected).IsEqualTo(4);
      await Assert.That(store.TryGet("secret.flag", out _)).IsFalse();
   }

   [Test]
   [Timeout(10000)]
   public async Task StaleFlagAndStaleGlobalKillVersionsAreIgnoredAndSnapshotBootstrapWorks(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var senderClient = await harness.ConnectClientAsync("ver-sender");
      var receiverClient = await harness.ConnectClientAsync("ver-receiver");

      var hub = new FlagChangeHub();
      var store = new InMemoryFlagStore(observers: [hub]);

      await store.SetAsync(FlagDefinition.CreateValue("ver.flag", FlagValue.FromInt32(500), @namespace: "v").WithStamp(5, DateTimeOffset.UtcNow, "init"), ct: ct);

      await using var sync = new MqttFlagClusterSync(receiverClient, store, new MqttFlagSyncOptions
      {
         NodeId = "ver-receiver",
         Namespace = "v"
      });

      await sync.StartAsync(ct);

      var staleDef = FlagDefinition.CreateValue("ver.flag", FlagValue.FromInt32(10), @namespace: "v").WithStamp(2, DateTimeOffset.UtcNow, "old");
      var stalePub = new PublishOptions(64)
      {
         TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/flags/v/flag/ver.flag"),
         Payload = new ReadOnlySequence<byte>(FlagJsonCodec.SerializeDefinition(staleDef)),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      stalePub.UserProperties.Add("flag.node"u8, "remote-1"u8);

      await senderClient.PublishAsync(stalePub, ct);

      var globalOnV10 = new PublishOptions(64)
      {
         TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/flags/v/_global_kill"),
         Payload = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes("""{"active":true,"version":10}""")),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      globalOnV10.UserProperties.Add("flag.node"u8, "remote-1"u8);

      var waitGlobalOn = WaitForKindAsync(hub, FlagChangeKind.GlobalKillSwitchToggled, ct);
      await senderClient.PublishAsync(globalOnV10, ct);
      await waitGlobalOn;

      var staleGlobalOffV4 = new PublishOptions(64)
      {
         TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/flags/v/_global_kill"),
         Payload = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes("""{"active":false,"version":4}""")),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      staleGlobalOffV4.UserProperties.Add("flag.node"u8, "remote-1"u8);

      await senderClient.PublishAsync(staleGlobalOffV4, ct);

      var freshDef = FlagDefinition.CreateValue("ver.flag", FlagValue.FromInt32(900), @namespace: "v").WithStamp(8, DateTimeOffset.UtcNow, "new");
      var freshPub = new PublishOptions(64)
      {
         TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/flags/v/flag/ver.flag"),
         Payload = new ReadOnlySequence<byte>(FlagJsonCodec.SerializeDefinition(freshDef)),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      freshPub.UserProperties.Add("flag.node"u8, "remote-1"u8);

      var waitFresh = WaitForKindAsync(hub, FlagChangeKind.Updated, ct);
      await senderClient.PublishAsync(freshPub, ct);
      await waitFresh;

      await Assert.That(store.TryGet("ver.flag", out var current) && current!.FallthroughValue.TryGetInt32(out var val) && val == 900).IsTrue();
      await Assert.That(store.GetSnapshot().GlobalKillSwitchActive).IsTrue();
   }

   [Test]
   [Timeout(10000)]
   public async Task DiExtensionPublishFullSnapshotAndOneWayModesWorkCleanly(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var pubClient = await harness.ConnectClientAsync("di-pub");
      var subClient = await harness.ConnectClientAsync("di-sub");

      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags()
         .UseMqttClusterSync(pubClient, o =>
         {
            o.NodeId = "di-pub";
            o.Namespace = "snap";
            o.ApplyRemoteChanges = false;
         });

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var pubStore = provider.GetRequiredService<InMemoryFlagStore>();
      var pubSync = provider.GetRequiredService<MqttFlagClusterSync>();

      await pubSync.StartAsync(ct);
      await pubStore.SetAsync(FlagDefinition.CreateBoolean("snap.a", true, @namespace: "snap"), ct: ct);
      await pubStore.SetGlobalKillSwitchAsync(true, ct: ct);
      await pubSync.PublishFullSnapshotAsync(FlagMutationContext.By("bootstrap"), ct);

      await Assert.That(pubSync.TotalPublished).IsGreaterThanOrEqualTo(4);

      var subHub = new FlagChangeHub();
      var subStore = new InMemoryFlagStore(observers: [subHub]);

      await using var subSync = new MqttFlagClusterSync(subClient, subStore, new MqttFlagSyncOptions
      {
         NodeId = "di-sub",
         Namespace = "snap",
         PublishLocalChanges = false
      });

      var waitHydrate = WaitForKindAsync(subHub, FlagChangeKind.Created, ct);
      await subSync.StartAsync(ct);
      await waitHydrate;

      await Assert.That(subStore.TryGet("snap.a", out _)).IsTrue();
      await subStore.SetAsync(FlagDefinition.CreateBoolean("local.only", true, @namespace: "snap"), ct: ct);
      await Assert.That(subSync.TotalPublished).IsEqualTo(0);

      subSync.Dispose();
      await subSync.DisposeAsync();
   }

   [Test]
   [Timeout(10000)]
   public async Task GlobalKillSwitchFromLowerSnapshotVersionNodeReplicatesAcrossCluster(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();

      var clientA = await harness.ConnectClientAsync("gk-node-a");
      var clientB = await harness.ConnectClientAsync("gk-node-b");
      var clientC = await harness.ConnectClientAsync("gk-node-c");

      var storeA = new InMemoryFlagStore(name: "node-a");
      var storeB = new InMemoryFlagStore(name: "node-b");
      var hubC = new FlagChangeHub();
      var storeC = new InMemoryFlagStore(observers: [hubC], name: "node-c");

      await using var syncA = new MqttFlagClusterSync(clientA, storeA, new MqttFlagSyncOptions { NodeId = "gk-node-a", Namespace = "prod" });
      await using var syncB = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions { NodeId = "gk-node-b", Namespace = "prod" });
      await using var syncC = new MqttFlagClusterSync(clientC, storeC, new MqttFlagSyncOptions { NodeId = "gk-node-c", Namespace = "prod" });

      storeA.AddObserver(syncA);
      storeB.AddObserver(syncB);
      storeC.AddObserver(syncC);

      await syncA.StartAsync(ct);
      await syncC.StartAsync(ct);

      for (var i = 0; i < 6; i++)
      {
         await storeA.SetAsync(FlagDefinition.CreateValue($"warmup.{i}", FlagValue.FromInt32(i), @namespace: "prod"), ct: ct);
      }

      var waitKillOn = WaitForKindAsync(hubC, FlagChangeKind.GlobalKillSwitchToggled, ct);
      await storeA.SetGlobalKillSwitchAsync(true, FlagMutationContext.By("ic-a", "Drill start"), ct);
      await waitKillOn;

      var waitKillOff = WaitForKindAsync(hubC, FlagChangeKind.GlobalKillSwitchToggled, ct);
      await storeA.SetGlobalKillSwitchAsync(false, FlagMutationContext.By("ic-a", "Drill end"), ct);
      await waitKillOff;

      await syncB.StartAsync(ct);

      var waitBarrier = WaitForKeyAsync(hubC, "sync.barrier", ct);
      await storeB.SetGlobalKillSwitchAsync(true, FlagMutationContext.By("ic-b", "Production outage"), ct);
      await storeB.SetAsync(FlagDefinition.CreateBoolean("sync.barrier", true, @namespace: "prod"), ct: ct);
      await waitBarrier;

      var evalC = new FlagEvaluator(storeC);
      await Assert.That(evalC.IsGlobalKillSwitchActive).IsTrue();
   }

   [Test]
   [Timeout(10000)]
   public async Task IncomingUpdateWithMismatchedTopicAndPayloadKeyIsRejected(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();

      var senderClient = await harness.ConnectClientAsync("mismatch-sender");
      var receiverClient = await harness.ConnectClientAsync("mismatch-receiver");

      const string secret = "topic-binding-secret";
      var keyBytes = Encoding.UTF8.GetBytes(secret);
      var hub = new FlagChangeHub();
      var store = new InMemoryFlagStore(observers: [hub]);

      await using var sync = new MqttFlagClusterSync(receiverClient, store, new MqttFlagSyncOptions
      {
         NodeId = "mismatch-receiver",
         Namespace = "sec",
         HmacSecret = secret
      });

      await sync.StartAsync(ct);

      var spoofedTopic = "beskar/flags/sec/flag/benign.flag";
      var spoofedTopicUtf8 = Encoding.UTF8.GetBytes(spoofedTopic);
      var spoofedPayload = FlagJsonCodec.SerializeDefinition(
         FlagDefinition.CreateBoolean("payments.admin-override", true, @namespace: "sec"));

      var spoofedSig = new byte[MqttFlagSignature.SignatureUtf8Length];
      MqttFlagSignature.WriteSignatureUtf8(spoofedTopicUtf8, spoofedPayload, keyBytes, spoofedSig);

      var spoofedPub = new PublishOptions(256)
      {
         TopicUtf8Bytes = spoofedTopicUtf8,
         Payload = new ReadOnlySequence<byte>(spoofedPayload),
         QualityOfService = QualityOfServiceType.AtLeastOnce,
         Retain = true
      };
      spoofedPub.UserProperties.Add("flag.node"u8, "other-node"u8);
      spoofedPub.UserProperties.Add("x-beskar-signature"u8, spoofedSig);

      var sentinelTopic = "beskar/flags/sec/flag/sync.sentinel";
      var sentinelTopicUtf8 = Encoding.UTF8.GetBytes(sentinelTopic);
      var sentinelPayload = FlagJsonCodec.SerializeDefinition(
         FlagDefinition.CreateBoolean("sync.sentinel", true, @namespace: "sec"));

      var sentinelSig = new byte[MqttFlagSignature.SignatureUtf8Length];
      MqttFlagSignature.WriteSignatureUtf8(sentinelTopicUtf8, sentinelPayload, keyBytes, sentinelSig);

      var sentinelPub = new PublishOptions(256)
      {
         TopicUtf8Bytes = sentinelTopicUtf8,
         Payload = new ReadOnlySequence<byte>(sentinelPayload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      sentinelPub.UserProperties.Add("flag.node"u8, "other-node"u8);
      sentinelPub.UserProperties.Add("x-beskar-signature"u8, sentinelSig);

      var waitSentinel = WaitForKeyAsync(hub, "sync.sentinel", ct);
      await senderClient.PublishAsync(spoofedPub, ct);
      await senderClient.PublishAsync(sentinelPub, ct);
      await waitSentinel;

      await Assert.That(store.TryGet("payments.admin-override", out _)).IsFalse();
      await Assert.That(sync.TotalRejected).IsEqualTo(1);
   }

   [Test]
   [Timeout(10000)]
   public async Task ClusterSyncOnlyPublishesFlagsMatchingConfiguredNamespace(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();

      var clientA = await harness.ConnectClientAsync("ns-node-a");
      var clientB = await harness.ConnectClientAsync("ns-node-b");

      var storeA = new InMemoryFlagStore(name: "ns-a");
      var hubB = new FlagChangeHub();
      var storeB = new InMemoryFlagStore(observers: [hubB], name: "ns-b");

      await using var syncA = new MqttFlagClusterSync(clientA, storeA, new MqttFlagSyncOptions { NodeId = "ns-node-a", Namespace = "billing" });
      await using var syncB = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions { NodeId = "ns-node-b", Namespace = "billing" });

      storeA.AddObserver(syncA);
      storeB.AddObserver(syncB);

      await syncA.StartAsync(ct);
      await syncB.StartAsync(ct);

      var waitBilling = WaitForKeyAsync(hubB, "billing.invoice-v2", ct);

      await storeA.SetAsync(FlagDefinition.CreateBoolean("internal.admin-backdoor", true, @namespace: "internal"), ct: ct);
      await storeA.SetAsync(FlagDefinition.CreateBoolean("billing.invoice-v2", true, @namespace: "billing"), ct: ct);

      await waitBilling;

      await Assert.That(storeB.TryGet("billing.invoice-v2", out _)).IsTrue();
      await Assert.That(storeB.TryGet("internal.admin-backdoor", out _)).IsFalse();
   }

   [Test]
   [Timeout(10000)]
   public async Task FullSnapshotRepublishPreservesPeerFlagVersionWithoutSpuriousUpdates(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();

      var clientA = await harness.ConnectClientAsync("ver-node-a");
      var clientB = await harness.ConnectClientAsync("ver-node-b");

      var storeA = new InMemoryFlagStore(name: "ver-a");
      var hubB = new FlagChangeHub();
      var storeB = new InMemoryFlagStore(observers: [hubB], name: "ver-b");

      await using var syncA = new MqttFlagClusterSync(clientA, storeA, new MqttFlagSyncOptions { NodeId = "ver-node-a", Namespace = "prod" });
      await using var syncB = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions { NodeId = "ver-node-b", Namespace = "prod" });

      storeA.AddObserver(syncA);
      storeB.AddObserver(syncB);

      await syncA.StartAsync(ct);
      await syncB.StartAsync(ct);

      var waitInitial = WaitForKeyAsync(hubB, "checkout.v2", ct);
      await storeA.SetAsync(FlagDefinition.CreateBoolean("checkout.v2", true, @namespace: "prod"), ct: ct);
      await waitInitial;

      var waitBarrier = WaitForKeyAsync(hubB, "sync.done", ct);
      await syncA.PublishFullSnapshotAsync(FlagMutationContext.By("bootstrap"), ct);
      await storeA.SetAsync(FlagDefinition.CreateBoolean("sync.done", true, @namespace: "prod"), ct: ct);
      await waitBarrier;

      await Assert.That(storeA.TryGet("checkout.v2", out var defA) && defA is not null).IsTrue();
      await Assert.That(storeB.TryGet("checkout.v2", out var defB) && defB is not null).IsTrue();
      await Assert.That(defB!.Version).IsEqualTo(defA!.Version);
   }

   [Test]
   [Timeout(10000)]
   public async Task ReplaceAllReplicatesReloadedSnapshotAcrossCluster(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();

      var clientA = await harness.ConnectClientAsync("rel-node-a");
      var clientB = await harness.ConnectClientAsync("rel-node-b");

      var storeA = new InMemoryFlagStore(name: "rel-a");
      var hubB = new FlagChangeHub();
      var storeB = new InMemoryFlagStore(observers: [hubB], name: "rel-b");

      await using var syncA = new MqttFlagClusterSync(clientA, storeA, new MqttFlagSyncOptions { NodeId = "rel-node-a", Namespace = "prod" });
      await using var syncB = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions { NodeId = "rel-node-b", Namespace = "prod" });

      storeA.AddObserver(syncA);
      storeB.AddObserver(syncB);

      await syncA.StartAsync(ct);
      await syncB.StartAsync(ct);

      var waitBarrier = WaitForKeyAsync(hubB, "after.reload", ct);

      await storeA.ReplaceAllAsync(
         [FlagDefinition.CreateBoolean("reloaded.feature", true, @namespace: "prod")],
         globalKillSwitchActive: true,
         ct: ct);

      await storeA.SetAsync(FlagDefinition.CreateBoolean("after.reload", true, @namespace: "prod"), ct: ct);
      await waitBarrier;

      await Assert.That(storeB.TryGet("reloaded.feature", out var replicated) && replicated!.Enabled).IsTrue();
      await Assert.That(storeB.GetSnapshot().GlobalKillSwitchActive).IsTrue();
   }

   private static async Task WaitForKeyAsync(FlagChangeHub hub, string expectedKey, CancellationToken ct)
   {
      using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
      cts.CancelAfter(TimeSpan.FromSeconds(5));

      await foreach (var evt in hub.WatchAsync(expectedKey, cts.Token))
      {
         if (string.Equals(evt.FlagKey, expectedKey, StringComparison.Ordinal))
         {
            return;
         }
      }
   }

   private static async Task WaitForKindAsync(FlagChangeHub hub, FlagChangeKind kind, CancellationToken ct)
   {
      using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
      cts.CancelAfter(TimeSpan.FromSeconds(5));

      await foreach (var evt in hub.WatchAsync(null, cts.Token))
      {
         if (evt.Kind == kind)
         {
            return;
         }
      }
   }
}
