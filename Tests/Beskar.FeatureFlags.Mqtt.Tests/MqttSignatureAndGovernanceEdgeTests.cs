using System.Buffers;
using System.Text;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Mqtt.Options;
using Beskar.FeatureFlags.Mqtt.Security;
using Beskar.FeatureFlags.Mqtt.Server;
using Beskar.FeatureFlags.Mqtt.Sync;
using Beskar.FeatureFlags.Mqtt.Tests.Helpers;
using Beskar.FeatureFlags.Stores;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Protocol.Enums;

namespace Beskar.FeatureFlags.Mqtt.Tests;

public sealed class MqttSignatureAndGovernanceEdgeTests
{
   [Test]
   public async Task SignatureSupportsLargeTopicsLargePayloadsAndRejectsWrongLengths()
   {
      var key = Encoding.UTF8.GetBytes("super-secret-signing-key");
      var longTopic = "beskar/flags/prod/flag/" + new string('a', 320);
      var longTopicUtf8 = Encoding.UTF8.GetBytes(longTopic);
      var largePayload = Encoding.UTF8.GetBytes(new string('b', 1024));
      var sig = new byte[MqttFlagSignature.SignatureUtf8Length];

      MqttFlagSignature.WriteSignatureUtf8(longTopicUtf8, largePayload, key, sig);

      await Assert.That(MqttFlagSignature.VerifySignature(longTopic.AsSpan(), largePayload, sig, key)).IsTrue();
      await Assert.That(MqttFlagSignature.VerifySignature(longTopic.AsSpan(), largePayload, sig[..10], key)).IsFalse();

      sig[10] = sig[10] == (byte)'a' ? (byte)'b' : (byte)'a';
      await Assert.That(MqttFlagSignature.VerifySignature(longTopic.AsSpan(), largePayload, sig, key)).IsFalse();
   }

   [Test]
   [Timeout(10000)]
   public async Task BrokerGovernanceIgnoresUnrelatedTopicsBlocksBadSignaturesAndDetachesOnDispose(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      const string secret = "gov-secret-123";
      var governance = new MqttFlagServerGovernance(harness.Server, secret);

      var client = await harness.ConnectClientAsync("gov-tester");

      var unrelatedAck = await client.PublishAsync(new PublishOptions(32)
      {
         TopicUtf8Bytes = "app/telemetry/cpu"u8.ToArray(),
         Payload = new ReadOnlySequence<byte>("{\"cpu\":42}"u8.ToArray()),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      }, ct);

      await Assert.That(unrelatedAck.Success.ReasonCode).IsEqualTo(PubAckReasonCode.Success);
      await Assert.That(governance.TotalAllowed).IsEqualTo(0);
      await Assert.That(governance.TotalBlocked).IsEqualTo(0);

      var badSigPub = new PublishOptions(128)
      {
         TopicUtf8Bytes = "beskar/flags/prod/flag/x"u8.ToArray(),
         Payload = new ReadOnlySequence<byte>("{}"u8.ToArray()),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      badSigPub.UserProperties.Add("X-BESKAR-SIGNATURE"u8, Encoding.UTF8.GetBytes("sha256=" + new string('f', 64)));

      var badSigAck = await client.PublishAsync(badSigPub, ct);

      await Assert.That(badSigAck.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);
      await Assert.That(governance.TotalBlocked).IsEqualTo(1);

      governance.Dispose();
      governance.Dispose();

      var postDisposeAck = await client.PublishAsync(badSigPub, ct);
      await Assert.That(postDisposeAck.Success.ReasonCode).IsEqualTo(PubAckReasonCode.Success);
   }

   [Test]
   [Timeout(10000)]
   public async Task MalformedGlobalKillPayloadIsRejectedAndStartAsyncIsIdempotent(CancellationToken ct)
   {
      await using var harness = await MqttFlagTestHarness.StartMemoryAsync();
      var sender = await harness.ConnectClientAsync("gk-sender");
      var receiver = await harness.ConnectClientAsync("gk-receiver");

      var rejectedSignal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
      var store = new InMemoryFlagStore();

      await using var sync = new MqttFlagClusterSync(receiver, store, new MqttFlagSyncOptions
      {
         NodeId = "gk-receiver",
         Namespace = "gk",
         OnRejectedMessage = (_, detail) => rejectedSignal.TrySetResult(detail)
      });

      await sync.StartAsync(ct);
      await sync.StartAsync(ct);

      var badGlobalKill = new PublishOptions(64)
      {
         TopicUtf8Bytes = "beskar/flags/gk/_global_kill"u8.ToArray(),
         Payload = new ReadOnlySequence<byte>("{\"wrong\":1}"u8.ToArray()),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      badGlobalKill.UserProperties.Add("flag.node"u8, "other"u8);

      await sender.PublishAsync(badGlobalKill, ct);

      var detail = await rejectedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
      await Assert.That(detail).Contains("global kill-switch");
      await Assert.That(sync.TotalRejected).IsEqualTo(1);
   }
}
