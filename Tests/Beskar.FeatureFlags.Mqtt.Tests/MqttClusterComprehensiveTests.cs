using System.Buffers;
using System.Text;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Mqtt.Options;
using Beskar.FeatureFlags.Mqtt.Security;
using Beskar.FeatureFlags.Mqtt.Server;
using Beskar.FeatureFlags.Mqtt.Sync;
using Beskar.FeatureFlags.Mqtt.Tests.Helpers;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Serialization;
using Beskar.FeatureFlags.Stores;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;

namespace Beskar.FeatureFlags.Mqtt.Tests;

public sealed class MqttClusterComprehensiveTests
{
   [Test]
   [Arguments("""{}""")]
   [Arguments("""{"active":"yes"}""")]
   [Arguments("""{"active":123}""")]
   [Arguments("""{"version":5}""")]
   [Arguments("""[]""")]
   [Arguments("""{broken""")]
   [Arguments("")]
   public async Task MalformedGlobalKillPayloadsAreRejectedCleanly(string badPayload)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var sender = await harness.ConnectClientAsync("gk-bad-sender");
      var receiver = await harness.ConnectClientAsync("gk-bad-receiver");

      var rejected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
      var store = new InMemoryFlagStore();

      await using var sync = new MqttFlagClusterSync(receiver, store, new MqttFlagSyncOptions
      {
         NodeId = "gk-bad-receiver",
         Namespace = "gk",
         OnRejectedMessage = (_, detail) => rejected.TrySetResult(detail)
      });

      await sync.StartAsync();

      var pub = new PublishOptions(64)
      {
         TopicUtf8Bytes = "beskar/flags/gk/_global_kill"u8.ToArray(),
         Payload = badPayload.Length == 0
            ? ReadOnlySequence<byte>.Empty
            : new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(badPayload)),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      pub.UserProperties.Add("flag.node"u8, "remote-1"u8);

      await sender.PublishAsync(pub);

      var detail = await rejected.Task.WaitAsync(TimeSpan.FromSeconds(5));
      await Assert.That(detail).Contains("global kill-switch");
      await Assert.That(sync.TotalRejected).IsEqualTo(1);
      await Assert.That(store.GetSnapshot().GlobalKillSwitchActive).IsFalse();
   }

   [Test]
   [Arguments("""{"key":123,"enabled":true}""")]
   [Arguments("""{"key":"f.bad","version":1.5}""")]
   [Arguments("""{"key":"f.bad","namespace":"other","enabled":true}""")]
   [Arguments("""{"key":"wrong.key","namespace":"sec","enabled":true}""")]
   [Arguments("""[]""")]
   [Arguments("""{not-json""")]
   public async Task InvalidOrMismatchedFlagPayloadsAreRejectedWithoutCrashingReceiver(string payloadJson)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var sender = await harness.ConnectClientAsync("bad-flag-sender");
      var receiver = await harness.ConnectClientAsync("bad-flag-receiver");

      var rejected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
      var store = new InMemoryFlagStore();

      await using var sync = new MqttFlagClusterSync(receiver, store, new MqttFlagSyncOptions
      {
         NodeId = "bad-flag-receiver",
         Namespace = "sec",
         OnRejectedMessage = (_, detail) => rejected.TrySetResult(detail)
      });

      await sync.StartAsync();

      var pub = new PublishOptions(128)
      {
         TopicUtf8Bytes = "beskar/flags/sec/flag/f.bad"u8.ToArray(),
         Payload = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(payloadJson)),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      pub.UserProperties.Add("flag.node"u8, "remote-1"u8);

      await sender.PublishAsync(pub);

      await rejected.Task.WaitAsync(TimeSpan.FromSeconds(5));
      await Assert.That(sync.TotalRejected).IsEqualTo(1);
      await Assert.That(store.GetSnapshot().Count).IsEqualTo(0);
   }

   [Test]
   [Timeout(10000)]
   public async Task UnsignedMessageWithSpoofedLocalNodeIdIsRejectedBeforeEchoCheck(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var attacker = await harness.ConnectClientAsync("spoof-attacker");
      var target = await harness.ConnectClientAsync("target-node");

      var rejected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
      var store = new InMemoryFlagStore();

      await using var sync = new MqttFlagClusterSync(target, store, new MqttFlagSyncOptions
      {
         NodeId = "target-node",
         Namespace = "sec",
         HmacSecret = "strict-hmac-secret",
         OnRejectedMessage = (_, detail) => rejected.TrySetResult(detail)
      });

      await sync.StartAsync(ct);

      var payload = FlagJsonCodec.SerializeDefinition(FlagDefinition.CreateBoolean("auth.gate", true, @namespace: "sec"));
      var pub = new PublishOptions(128)
      {
         TopicUtf8Bytes = "beskar/flags/sec/flag/auth.gate"u8.ToArray(),
         Payload = new ReadOnlySequence<byte>(payload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      pub.UserProperties.Add("flag.node"u8, "target-node"u8);

      await attacker.PublishAsync(pub, ct);

      var detail = await rejected.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
      await Assert.That(detail).Contains("HMAC");
      await Assert.That(sync.TotalRejected).IsEqualTo(1);
      await Assert.That(store.TryGet("auth.gate", out _)).IsFalse();
   }

   [Test]
   [Timeout(10000)]
   public async Task WriteOnlyAdminNodeGlobalKillSwitchReplicatesEvenAfterHighVolumePeerWrites(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var busyClient = await harness.ConnectClientAsync("busy-node");
      var opsClient = await harness.ConnectClientAsync("ops-cli");
      var edgeClient = await harness.ConnectClientAsync("edge-worker");

      var busyStore = new InMemoryFlagStore();
      var opsStore = new InMemoryFlagStore();
      var edgeHub = new FlagChangeHub();
      var edgeStore = new InMemoryFlagStore(observers: [edgeHub]);

      await using var busySync = new MqttFlagClusterSync(busyClient, busyStore, new MqttFlagSyncOptions { NodeId = "busy-node", Namespace = "prod" });
      await using var opsSync = new MqttFlagClusterSync(opsClient, opsStore, new MqttFlagSyncOptions { NodeId = "ops-cli", Namespace = "prod", ApplyRemoteChanges = false });
      await using var edgeSync = new MqttFlagClusterSync(edgeClient, edgeStore, new MqttFlagSyncOptions { NodeId = "edge-worker", Namespace = "prod" });

      busyStore.AddObserver(busySync);
      opsStore.AddObserver(opsSync);

      await busySync.StartAsync(ct);
      await edgeSync.StartAsync(ct);

      for (var i = 0; i < 15; i++)
      {
         await busyStore.SetAsync(FlagDefinition.CreateValue($"flag.{i}", FlagValue.FromInt32(i), @namespace: "prod"), ct: ct);
      }

      var waitOn = WaitForGlobalKillAsync(edgeHub, true, ct);
      await busyStore.SetGlobalKillSwitchAsync(true, ct: ct);
      await waitOn;

      var waitOff = WaitForGlobalKillAsync(edgeHub, false, ct);
      await busyStore.SetGlobalKillSwitchAsync(false, ct: ct);
      await waitOff;

      var waitOpsOn = WaitForGlobalKillAsync(edgeHub, true, ct);
      await opsStore.SetGlobalKillSwitchAsync(true, FlagMutationContext.By("ops-cli", "Outage"), ct);
      await waitOpsOn;

      await Assert.That(new FlagEvaluator(edgeStore).IsGlobalKillSwitchActive).IsTrue();
   }

   [Test]
   [Timeout(10000)]
   public async Task TwoNamespacesSharingStoreAndBrokerStayCompletelyIsolatedAcrossAllOperations(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var pubClient = await harness.ConnectClientAsync("multi-ns-pub");
      var billingClient = await harness.ConnectClientAsync("billing-sub");
      var shippingClient = await harness.ConnectClientAsync("shipping-sub");

      var sharedStore = new InMemoryFlagStore();
      var billingHub = new FlagChangeHub();
      var billingStore = new InMemoryFlagStore(observers: [billingHub]);
      var shippingHub = new FlagChangeHub();
      var shippingStore = new InMemoryFlagStore(observers: [shippingHub]);

      await using var billingPubSync = new MqttFlagClusterSync(pubClient, sharedStore, new MqttFlagSyncOptions { NodeId = "pub-billing", Namespace = "billing", ApplyRemoteChanges = false });
      await using var shippingPubSync = new MqttFlagClusterSync(pubClient, sharedStore, new MqttFlagSyncOptions { NodeId = "pub-shipping", Namespace = "shipping", ApplyRemoteChanges = false });
      await using var billingSubSync = new MqttFlagClusterSync(billingClient, billingStore, new MqttFlagSyncOptions { NodeId = "billing-sub", Namespace = "billing", PublishLocalChanges = false });
      await using var shippingSubSync = new MqttFlagClusterSync(shippingClient, shippingStore, new MqttFlagSyncOptions { NodeId = "shipping-sub", Namespace = "shipping", PublishLocalChanges = false });

      sharedStore.AddObserver(billingPubSync);
      sharedStore.AddObserver(shippingPubSync);

      await billingSubSync.StartAsync(ct);
      await shippingSubSync.StartAsync(ct);

      var waitBilling = WaitForKeyAsync(billingHub, "bill.v2", ct);
      var waitShipping = WaitForKeyAsync(shippingHub, "ship.v2", ct);

      await sharedStore.SetAsync(FlagDefinition.CreateBoolean("bill.v2", true, @namespace: "billing"), ct: ct);
      await sharedStore.SetAsync(FlagDefinition.CreateBoolean("ship.v2", true, @namespace: "shipping"), ct: ct);

      await Task.WhenAll(waitBilling, waitShipping);

      await Assert.That(billingStore.TryGet("bill.v2", out _)).IsTrue();
      await Assert.That(billingStore.TryGet("ship.v2", out _)).IsFalse();
      await Assert.That(shippingStore.TryGet("ship.v2", out _)).IsTrue();
      await Assert.That(shippingStore.TryGet("bill.v2", out _)).IsFalse();

      await billingPubSync.PublishFullSnapshotAsync(ct: ct);
      await Assert.That(shippingStore.TryGet("bill.v2", out _)).IsFalse();
   }

   [Test]
   [Timeout(10000)]
   public async Task ReplaceAllPublishesTombstonesForRemovedFlagsAndAddsNewFlags(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var clientA = await harness.ConnectClientAsync("tomb-a");
      var clientB = await harness.ConnectClientAsync("tomb-b");

      var storeA = new InMemoryFlagStore();
      var hubB = new FlagChangeHub();
      var storeB = new InMemoryFlagStore(observers: [hubB]);

      await using var syncA = new MqttFlagClusterSync(clientA, storeA, new MqttFlagSyncOptions { NodeId = "tomb-a", Namespace = "prod" });
      await using var syncB = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions { NodeId = "tomb-b", Namespace = "prod" });

      storeA.AddObserver(syncA);
      await syncB.StartAsync(ct);

      var waitInitial = WaitForKeyAsync(hubB, "old.flag", ct);
      await storeA.SetAsync(FlagDefinition.CreateBoolean("old.flag", true, @namespace: "prod"), ct: ct);
      await waitInitial;

      var waitNew = WaitForKeyAsync(hubB, "new.flag", ct);
      var waitDeleted = WaitForKindAsync(hubB, "old.flag", FlagChangeKind.Deleted, ct);

      await storeA.ReplaceAllAsync(
         [FlagDefinition.CreateBoolean("new.flag", true, @namespace: "prod")],
         globalKillSwitchActive: false,
         ct: ct);

      await Task.WhenAll(waitNew, waitDeleted);

      await Assert.That(storeB.TryGet("old.flag", out _)).IsFalse();
      await Assert.That(storeB.TryGet("new.flag", out _)).IsTrue();
   }

   [Test]
   [Timeout(10000)]
   public async Task RepeatedFullSnapshotSyncEmitsZeroPhantomUpdatesOnPeer(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var clientA = await harness.ConnectClientAsync("idem-a");
      var clientB = await harness.ConnectClientAsync("idem-b");

      var storeA = new InMemoryFlagStore();
      var hubB = new FlagChangeHub();
      var storeB = new InMemoryFlagStore(observers: [hubB]);

      await using var syncA = new MqttFlagClusterSync(clientA, storeA, new MqttFlagSyncOptions { NodeId = "idem-a", Namespace = "prod" });
      await using var syncB = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions { NodeId = "idem-b", Namespace = "prod" });

      storeA.AddObserver(syncA);
      await syncB.StartAsync(ct);

      var waitInit = WaitForKeyAsync(hubB, "stable.flag", ct);
      await storeA.SetAsync(FlagDefinition.CreateValue("stable.flag", FlagValue.FromInt32(42), @namespace: "prod"), ct: ct);
      await waitInit;

      var appliedAfterInit = syncB.TotalApplied;

      await syncA.PublishFullSnapshotAsync(ct: ct);
      await syncA.PublishFullSnapshotAsync(ct: ct);
      await syncA.PublishFullSnapshotAsync(ct: ct);

      var waitSentinel = WaitForKeyAsync(hubB, "sentinel.flag", ct);
      await storeA.SetAsync(FlagDefinition.CreateBoolean("sentinel.flag", true, @namespace: "prod"), ct: ct);
      await waitSentinel;

      await Assert.That(storeB.TryGet("stable.flag", out var defB) && defB!.Version == 1).IsTrue();
      await Assert.That(syncB.TotalApplied).IsEqualTo(appliedAfterInit + 1);
   }

   [Test]
   [Timeout(10000)]
   public async Task ConcurrentStartAsyncCallsCreateSingleSubscriptionAndDisposeUnregistersObserver(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var clientA = await harness.ConnectClientAsync("conc-start-a");
      var clientB = await harness.ConnectClientAsync("conc-start-b");

      var storeA = new InMemoryFlagStore();
      var hubB = new FlagChangeHub();
      var storeB = new InMemoryFlagStore(observers: [hubB]);

      var syncA = new MqttFlagClusterSync(clientA, storeA, new MqttFlagSyncOptions { NodeId = "conc-start-a", Namespace = "prod" });
      await using var syncB = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions { NodeId = "conc-start-b", Namespace = "prod" });

      storeA.AddObserver(syncA);

      await Task.WhenAll(
         syncB.StartAsync(ct).AsTask(),
         syncB.StartAsync(ct).AsTask(),
         syncB.StartAsync(ct).AsTask(),
         syncB.StartAsync(ct).AsTask());

      var waitFirst = WaitForKeyAsync(hubB, "single.delivery", ct);
      await storeA.SetAsync(FlagDefinition.CreateBoolean("single.delivery", true, @namespace: "prod"), ct: ct);
      await waitFirst;

      await Assert.That(syncB.TotalApplied).IsEqualTo(1);

      var publishedBeforeDispose = syncA.TotalPublished;
      await syncA.DisposeAsync();

      await storeA.SetAsync(FlagDefinition.CreateBoolean("after.dispose", true, @namespace: "prod"), ct: ct);
      await Assert.That(syncA.TotalPublished).IsEqualTo(publishedBeforeDispose);
   }

   [Test]
   [Timeout(10000)]
   [Arguments("beskar/flags", "x-beskar-signature")]
   [Arguments("custom/prefix/", "x-custom-hmac")]
   public async Task BrokerGovernanceSupportsCustomPrefixAndHeaderAndBlocksCrossTopicReplay(
      string topicPrefix,
      string headerName,
      CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      const string secret = "custom-gov-secret";
      var keyBytes = Encoding.UTF8.GetBytes(secret);
      var cleanPrefix = topicPrefix.TrimEnd('/');

      using var governance = new MqttFlagServerGovernance(harness.Server, secret, topicPrefix, headerName);
      var client = await harness.ConnectClientAsync("custom-gov-client");

      var validTopic = $"{cleanPrefix}/prod/flag/allowed";
      var replayTopic = $"{cleanPrefix}/prod/flag/stolen";
      var payload = "{\"key\":\"allowed\"}"u8.ToArray();
      var sig = new byte[MqttFlagSignature.SignatureUtf8Length];

      MqttFlagSignature.WriteSignatureUtf8(Encoding.UTF8.GetBytes(validTopic), payload, keyBytes, sig);

      var validPub = new PublishOptions(128)
      {
         TopicUtf8Bytes = Encoding.UTF8.GetBytes(validTopic),
         Payload = new ReadOnlySequence<byte>(payload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      validPub.UserProperties.Add(Encoding.UTF8.GetBytes(headerName), sig);

      var validAck = await client.PublishAsync(validPub, ct);
      await Assert.That(validAck.Success.ReasonCode).IsEqualTo(PubAckReasonCode.Success);
      await Assert.That(governance.TotalAllowed).IsEqualTo(1);

      var replayPub = new PublishOptions(128)
      {
         TopicUtf8Bytes = Encoding.UTF8.GetBytes(replayTopic),
         Payload = new ReadOnlySequence<byte>(payload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      replayPub.UserProperties.Add(Encoding.UTF8.GetBytes(headerName), sig);

      var replayAck = await client.PublishAsync(replayPub, ct);
      await Assert.That(replayAck.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);
      await Assert.That(governance.TotalBlocked).IsEqualTo(1);
   }

   [Test]
   public async Task ServerGovernanceAndSyncConstructorsGuardNullAndWhitespaceArguments()
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var client = await harness.ConnectClientAsync("guard-client");
      var store = new InMemoryFlagStore();

      await Assert.That(() => new MqttFlagServerGovernance(null!, "secret")).Throws<ArgumentNullException>();
      await Assert.That(() => new MqttFlagServerGovernance(harness.Server, "   ")).Throws<ArgumentException>();
      await Assert.That(() => new MqttFlagClusterSync(null!, store)).Throws<ArgumentNullException>();
      await Assert.That(() => new MqttFlagClusterSync(client, null!)).Throws<ArgumentNullException>();
      await Assert.That(() => new MqttFlagClusterSync(client, store, new MqttFlagSyncOptions { Namespace = "///" })).Throws<ArgumentException>();
      await Assert.That(() => new MqttFlagClusterSync(client, store, new MqttFlagSyncOptions { TopicPrefix = "///" })).Throws<ArgumentException>();
      await Assert.That(() => new MqttFlagClusterSync(client, store, new MqttFlagSyncOptions { TopicPrefix = "   " })).Throws<ArgumentException>();
      await Assert.That(() => new MqttFlagClusterSync(client, store, new MqttFlagSyncOptions { NodeId = "   " })).Throws<ArgumentException>();
   }

   [Test]
   [Timeout(10000)]
   [Arguments(FlagValueKind.Boolean)]
   [Arguments(FlagValueKind.Int32)]
   [Arguments(FlagValueKind.Int64)]
   [Arguments(FlagValueKind.Double)]
   [Arguments(FlagValueKind.Decimal)]
   [Arguments(FlagValueKind.String)]
   [Arguments(FlagValueKind.TimeSpan)]
   [Arguments(FlagValueKind.DateTimeOffset)]
   [Arguments(FlagValueKind.Json)]
   public async Task SignedClusterReplicationRoundTripsEveryFlagValueKindWithGovernanceAndMetadata(
      FlagValueKind kind,
      CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      const string secret = "roundtrip-hmac-secret-v1";
      using var governance = new MqttFlagServerGovernance(harness.Server, secret);

      var clientA = await harness.ConnectClientAsync("rt-a");
      var clientB = await harness.ConnectClientAsync("rt-b");

      var storeA = new InMemoryFlagStore();
      var receivedEvent = new TaskCompletionSource<FlagChangeEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
      var hubB = new FlagChangeHub();
      var storeB = new InMemoryFlagStore(observers: [hubB]);

      await using var syncA = new MqttFlagClusterSync(clientA, storeA, new MqttFlagSyncOptions
      {
         NodeId = "rt-a",
         Namespace = "prod",
         HmacSecret = secret
      });

      await using var syncB = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions
      {
         NodeId = "rt-b",
         Namespace = "prod",
         HmacSecret = secret
      });

      storeA.AddObserver(syncA);
      await syncB.StartAsync(ct);

      var expectedValue = CreateSampleValue(kind);
      var key = $"rt.{kind.ToFastString().ToLowerInvariant()}";
      var watchTask = CaptureEventForKeyAsync(hubB, key, ct);

      await storeA.SetAsync(
         FlagDefinition.CreateValue(key, expectedValue, @namespace: "prod"),
         FlagMutationContext.By("release-bot", $"Publish {kind}"),
         ct);

      var evt = await watchTask;
      receivedEvent.TrySetResult(evt);

      await Assert.That(storeB.TryGet(key, out var replicated)).IsTrue();
      await Assert.That(replicated!.FallthroughValue.Kind).IsEqualTo(kind);
      await Assert.That(replicated.FallthroughValue).IsEqualTo(expectedValue);
      await Assert.That(evt.Actor).IsEqualTo("release-bot");
      await Assert.That(evt.Reason).IsEqualTo($"Publish {kind}");
      await Assert.That(evt.Source).IsEqualTo("mqtt:rt-a");
      await Assert.That(governance.TotalAllowed).IsGreaterThanOrEqualTo(1);
      await Assert.That(governance.TotalBlocked).IsEqualTo(0);
   }

   [Test]
   [Timeout(10000)]
   public async Task StaleFlagVersionIsIgnoredWhileEqualVersionWithDifferentPayloadIsApplied(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var sender = await harness.ConnectClientAsync("ver-sender");
      var receiver = await harness.ConnectClientAsync("ver-receiver");

      var hub = new FlagChangeHub();
      var store = new InMemoryFlagStore(observers: [hub]);

      await store.SetAsync(FlagDefinition.CreateValue("ver.flag", FlagValue.FromInt32(10), @namespace: "prod"), ct: ct);
      await store.SetAsync(FlagDefinition.CreateValue("ver.flag", FlagValue.FromInt32(20), @namespace: "prod"), ct: ct);
      await store.SetAsync(FlagDefinition.CreateValue("ver.flag", FlagValue.FromInt32(30), @namespace: "prod"), ct: ct);

      await using var sync = new MqttFlagClusterSync(receiver, store, new MqttFlagSyncOptions
      {
         NodeId = "ver-receiver",
         Namespace = "prod"
      });

      await sync.StartAsync(ct);

      var staleDef = FlagDefinition.CreateValue("ver.flag", FlagValue.FromInt32(999), @namespace: "prod")
         .WithStamp(1, DateTimeOffset.UtcNow, "old-peer");

      await PublishRawAsync(sender, "beskar/flags/prod/flag/ver.flag", FlagJsonCodec.SerializeDefinition(staleDef), "peer-old", ct);

      var equalDifferentDef = FlagDefinition.CreateValue("ver.flag", FlagValue.FromInt32(40), @namespace: "prod")
         .WithStamp(3, DateTimeOffset.UtcNow, "peer-new");

      var waitUpdate = WaitForKeyAsync(hub, "ver.flag", ct);
      await PublishRawAsync(sender, "beskar/flags/prod/flag/ver.flag", FlagJsonCodec.SerializeDefinition(equalDifferentDef), "peer-new", ct);
      await waitUpdate;

      await Assert.That(store.TryGet("ver.flag", out var current)).IsTrue();
      await Assert.That(current!.FallthroughValue).IsEqualTo(FlagValue.FromInt32(40));
      await Assert.That(sync.TotalApplied).IsEqualTo(1);
   }

   [Test]
   [Timeout(10000)]
   public async Task GlobalKillSwitchHandlesVersionlessPayloadIgnoresUnknownFieldsAndDropsStaleVersions(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var sender = await harness.ConnectClientAsync("gk-ver-sender");
      var receiver = await harness.ConnectClientAsync("gk-ver-receiver");

      var hub = new FlagChangeHub();
      var store = new InMemoryFlagStore(observers: [hub]);

      await using var sync = new MqttFlagClusterSync(receiver, store, new MqttFlagSyncOptions
      {
         NodeId = "gk-ver-receiver",
         Namespace = "prod"
      });

      await sync.StartAsync(ct);

      var waitLegacyOn = WaitForGlobalKillAsync(hub, true, ct);
      await PublishRawAsync(sender, "beskar/flags/prod/_global_kill", "{\"extra\":{\"nested\":1},\"active\":true}"u8.ToArray(), "legacy-peer", ct);
      await waitLegacyOn;

      var waitHighVersionOff = WaitForGlobalKillAsync(hub, false, ct);
      await PublishRawAsync(sender, "beskar/flags/prod/_global_kill", "{\"active\":false,\"version\":500}"u8.ToArray(), "peer-1", ct);
      await waitHighVersionOff;

      await PublishRawAsync(sender, "beskar/flags/prod/_global_kill", "{\"active\":true,\"version\":499}"u8.ToArray(), "peer-stale", ct);
      await PublishRawAsync(sender, "beskar/flags/prod/_global_kill", "{\"active\":false,\"version\":500}"u8.ToArray(), "peer-dup", ct);

      var waitSentinel = WaitForKeyAsync(hub, "gk.sentinel", ct);
      await PublishRawAsync(
         sender,
         "beskar/flags/prod/flag/gk.sentinel",
         FlagJsonCodec.SerializeDefinition(FlagDefinition.CreateBoolean("gk.sentinel", true, @namespace: "prod")),
         "peer-1",
         ct);
      await waitSentinel;

      await Assert.That(store.GetSnapshot().GlobalKillSwitchActive).IsFalse();
      await Assert.That(sync.TotalApplied).IsEqualTo(3);
   }

   [Test]
   [Timeout(10000)]
   public async Task IncomingMessageWithoutNodeHeaderUsesRemoteFallbackSource(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var sender = await harness.ConnectClientAsync("anon-sender");
      var receiver = await harness.ConnectClientAsync("anon-receiver");

      var hub = new FlagChangeHub();
      var store = new InMemoryFlagStore(observers: [hub]);

      await using var sync = new MqttFlagClusterSync(receiver, store, new MqttFlagSyncOptions
      {
         NodeId = "anon-receiver",
         Namespace = "prod"
      });

      await sync.StartAsync(ct);

      var watchTask = CaptureEventForKeyAsync(hub, "anon.flag", ct);
      var payload = FlagJsonCodec.SerializeDefinition(FlagDefinition.CreateBoolean("anon.flag", true, @namespace: "prod"));

      var pub = new PublishOptions(128)
      {
         TopicUtf8Bytes = "beskar/flags/prod/flag/anon.flag"u8.ToArray(),
         Payload = new ReadOnlySequence<byte>(payload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };

      await sender.PublishAsync(pub, ct);

      var evt = await watchTask;
      await Assert.That(evt.Source).IsEqualTo("mqtt:remote");
      await Assert.That(evt.Actor).IsNull();
      await Assert.That(evt.Reason).IsNull();
   }

   [Test]
   [Timeout(10000)]
   public async Task DuplicateHmacHeaderIsRejectedByReceiverAndBlockedByServerGovernance(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      const string secret = "dup-header-secret";

      var sender = await harness.ConnectClientAsync("dup-sender");
      var receiver = await harness.ConnectClientAsync("dup-receiver");
      var rejected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
      var store = new InMemoryFlagStore();

      await using var sync = new MqttFlagClusterSync(receiver, store, new MqttFlagSyncOptions
      {
         NodeId = "dup-receiver",
         Namespace = "sec",
         HmacSecret = secret,
         OnRejectedMessage = (_, detail) => rejected.TrySetResult(detail)
      });

      await sync.StartAsync(ct);

      var topic = "beskar/flags/sec/flag/dup.test";
      var payload = FlagJsonCodec.SerializeDefinition(FlagDefinition.CreateBoolean("dup.test", true, @namespace: "sec"));
      var sig = new byte[MqttFlagSignature.SignatureUtf8Length];
      MqttFlagSignature.WriteSignatureUtf8(Encoding.UTF8.GetBytes(topic), payload, Encoding.UTF8.GetBytes(secret), sig);

      var dupPub = new PublishOptions(256)
      {
         TopicUtf8Bytes = Encoding.UTF8.GetBytes(topic),
         Payload = new ReadOnlySequence<byte>(payload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      dupPub.UserProperties.Add("x-beskar-signature"u8, sig);
      dupPub.UserProperties.Add("X-BESKAR-SIGNATURE"u8, sig);

      await sender.PublishAsync(dupPub, ct);

      var detail = await rejected.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
      await Assert.That(detail).Contains("Duplicate");
      await Assert.That(store.TryGet("dup.test", out _)).IsFalse();

      using var governance = new MqttFlagServerGovernance(harness.Server, secret);
      var ack = await sender.PublishAsync(dupPub, ct);

      await Assert.That(ack.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);
      await Assert.That(governance.TotalBlocked).IsEqualTo(1);
   }

   [Test]
   [Timeout(10000)]
   public async Task GovernanceIgnoresUnrelatedTopicsAndDisposalDetachesInterceptorIdempotently(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var governance = new MqttFlagServerGovernance(harness.Server, "gov-lifecycle-secret");
      var client = await harness.ConnectClientAsync("gov-lifecycle-client");

      var unrelatedPub = new PublishOptions(64)
      {
         TopicUtf8Bytes = "telemetry/cpu/node-1"u8.ToArray(),
         Payload = new ReadOnlySequence<byte>("{\"pct\":42}"u8.ToArray()),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };

      var unrelatedAck = await client.PublishAsync(unrelatedPub, ct);
      await Assert.That(unrelatedAck.Success.ReasonCode).IsEqualTo(PubAckReasonCode.Success);
      await Assert.That(governance.TotalAllowed).IsEqualTo(0);
      await Assert.That(governance.TotalBlocked).IsEqualTo(0);

      var unsignedFlagPub = new PublishOptions(64)
      {
         TopicUtf8Bytes = "beskar/flags/prod/flag/unsigned"u8.ToArray(),
         Payload = new ReadOnlySequence<byte>("{}"u8.ToArray()),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };

      var blockedAck = await client.PublishAsync(unsignedFlagPub, ct);
      await Assert.That(blockedAck.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);
      await Assert.That(governance.TotalBlocked).IsEqualTo(1);

      governance.Dispose();
      governance.Dispose();

      var postDisposeAck = await client.PublishAsync(unsignedFlagPub, ct);
      await Assert.That(postDisposeAck.Success.ReasonCode).IsEqualTo(PubAckReasonCode.Success);
      await Assert.That(governance.TotalBlocked).IsEqualTo(1);
   }

   [Test]
   [Timeout(10000)]
   public async Task DisposedClusterSyncThrowsOnStartAndSnapshotAndIgnoresCallbacks(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var client = await harness.ConnectClientAsync("disp-client");
      var store = new InMemoryFlagStore();
      var sync = new MqttFlagClusterSync(client, store, new MqttFlagSyncOptions
      {
         NodeId = "disp-client",
         Namespace = "prod",
         HmacSecret = "zeroed-on-dispose"
      });

      await sync.DisposeAsync();
      await sync.DisposeAsync();

      await Assert.That(async () => await sync.StartAsync(ct)).Throws<ObjectDisposedException>();
      await Assert.That(async () => await sync.PublishFullSnapshotAsync(ct: ct)).Throws<ObjectDisposedException>();

      await sync.OnFlagChangedAsync(new FlagChangeEvent
      {
         FlagKey = "after.dispose",
         Namespace = "prod",
         Kind = FlagChangeKind.Created,
         Version = 1,
         OccurredAtUtc = DateTimeOffset.UtcNow,
         Current = FlagDefinition.CreateBoolean("after.dispose", true, @namespace: "prod")
      }, ct);

      await Assert.That(sync.TotalPublished).IsEqualTo(0);
   }

   [Test]
   [Timeout(10000)]
   public async Task PublishLocalChangesFalseAndApplyRemoteChangesFalseRespectModeFlags(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var clientA = await harness.ConnectClientAsync("mode-a");
      var clientB = await harness.ConnectClientAsync("mode-b");

      var storeA = new InMemoryFlagStore();
      var storeB = new InMemoryFlagStore();

      await using var readOnlySync = new MqttFlagClusterSync(clientA, storeA, new MqttFlagSyncOptions
      {
         NodeId = "mode-a",
         Namespace = "prod",
         PublishLocalChanges = false,
         ApplyRemoteChanges = false
      });

      await using var writerSync = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions
      {
         NodeId = "mode-b",
         Namespace = "prod"
      });

      storeA.AddObserver(readOnlySync);
      storeB.AddObserver(writerSync);

      await readOnlySync.StartAsync(ct);

      await storeA.SetAsync(FlagDefinition.CreateBoolean("local.suppressed", true, @namespace: "prod"), ct: ct);
      await storeB.SetAsync(FlagDefinition.CreateBoolean("remote.suppressed", true, @namespace: "prod"), ct: ct);

      await Assert.That(readOnlySync.TotalPublished).IsEqualTo(0);
      await Assert.That(readOnlySync.TotalApplied).IsEqualTo(0);
      await Assert.That(storeA.TryGet("remote.suppressed", out _)).IsFalse();
   }

   private static FlagValue CreateSampleValue(FlagValueKind kind)
      => kind switch
      {
         FlagValueKind.Boolean => FlagValue.True,
         FlagValueKind.Int32 => FlagValue.FromInt32(-42019),
         FlagValueKind.Int64 => FlagValue.FromInt64(9_876_543_210_123L),
         FlagValueKind.Double => FlagValue.FromDouble(3.14159265358979d),
         FlagValueKind.Decimal => FlagValue.FromDecimal(123456.789012m),
         FlagValueKind.String => FlagValue.FromString("hello-mqtt-日本語"),
         FlagValueKind.TimeSpan => FlagValue.FromTimeSpan(TimeSpan.FromMinutes(15) + TimeSpan.FromMilliseconds(250)),
         FlagValueKind.DateTimeOffset => FlagValue.FromDateTimeOffset(new DateTimeOffset(2026, 6, 15, 14, 30, 45, TimeSpan.Zero)),
         FlagValueKind.Json => FlagValue.FromJson("{\"tier\":\"enterprise\",\"limits\":[10,20,30]}"),
         _ => FlagValue.None
      };

   private static async Task PublishRawAsync(
      IMqttClient client,
      string topic,
      byte[] payload,
      string originNode,
      CancellationToken ct)
   {
      var pub = new PublishOptions(256)
      {
         TopicUtf8Bytes = Encoding.UTF8.GetBytes(topic),
         Payload = payload.Length == 0 ? ReadOnlySequence<byte>.Empty : new ReadOnlySequence<byte>(payload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      pub.UserProperties.Add("flag.node"u8, Encoding.UTF8.GetBytes(originNode));
      await client.PublishAsync(pub, ct);
   }

   private static async Task<FlagChangeEvent> CaptureEventForKeyAsync(FlagChangeHub hub, string expectedKey, CancellationToken ct)
   {
      using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
      cts.CancelAfter(TimeSpan.FromSeconds(5));

      await foreach (var evt in hub.WatchAsync(expectedKey, cts.Token))
      {
         if (string.Equals(evt.FlagKey, expectedKey, StringComparison.Ordinal))
         {
            return evt;
         }
      }

      throw new TimeoutException($"Timed out waiting for key '{expectedKey}'.");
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

   private static async Task WaitForKindAsync(
      FlagChangeHub hub,
      string expectedKey,
      FlagChangeKind kind,
      CancellationToken ct)
   {
      using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
      cts.CancelAfter(TimeSpan.FromSeconds(5));

      await foreach (var evt in hub.WatchAsync(expectedKey, cts.Token))
      {
         if (evt.Kind == kind)
         {
            return;
         }
      }
   }

   private static async Task WaitForGlobalKillAsync(FlagChangeHub hub, bool expectedActive, CancellationToken ct)
   {
      using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
      cts.CancelAfter(TimeSpan.FromSeconds(5));

      await foreach (var evt in hub.WatchAsync("*", cts.Token))
      {
         if (evt.Kind == FlagChangeKind.GlobalKillSwitchToggled && evt.GlobalKillSwitchActive == expectedActive)
         {
            return;
         }
      }
   }
}
