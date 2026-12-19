using System.Buffers;
using System.Text;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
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
