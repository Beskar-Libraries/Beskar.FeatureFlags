using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Beskar.FeatureFlags.Mqtt.Security;
using Beskar.FeatureFlags.Mqtt.Tests.Helpers;
using Beskar.Mqtt.Protocol.Collections;
using Beskar.Mqtt.Protocol.Enums;

namespace Beskar.FeatureFlags.Mqtt.Tests;

public sealed class MqttSignatureComprehensiveTests
{
   [Test]
   [Arguments("beskar/flags/prod/flag/a", "")]
   [Arguments("beskar/flags/prod/flag/a", "{}")]
   [Arguments("beskar/flags/prod/flag/checkout.express", "{\"key\":\"checkout.express\",\"enabled\":true}")]
   [Arguments("beskar/flags/prod/_global_kill", "{\"active\":true,\"version\":42}")]
   [Arguments("beskar/flags/eu/flag/unicode-🚀", "{\"text\":\"日本語\"}")]
   public async Task WriteAndVerifySignatureProduceLowercaseSha256FormatAndValidateDeterministically(
      string topic,
      string payload)
   {
      var key = Encoding.UTF8.GetBytes("shared-cluster-key");
      var topicUtf8 = Encoding.UTF8.GetBytes(topic);
      var payloadUtf8 = Encoding.UTF8.GetBytes(payload);
      var sig = new byte[MqttFlagSignature.SignatureUtf8Length];

      MqttFlagSignature.WriteSignatureUtf8(topicUtf8, payloadUtf8, key, sig);

      var sigText = Encoding.UTF8.GetString(sig);

      await Assert.That(sigText.Length).IsEqualTo(71);
      await Assert.That(sigText.StartsWith("sha256=", StringComparison.Ordinal)).IsTrue();
      await Assert.That(sigText).IsEqualTo(sigText.ToLowerInvariant());
      await Assert.That(MqttFlagSignature.VerifySignature(topic.AsSpan(), payloadUtf8, sig, key)).IsTrue();
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(255)]
   [Arguments(256)]
   [Arguments(257)]
   [Arguments(511)]
   [Arguments(512)]
   [Arguments(513)]
   [Arguments(4096)]
   public async Task SignatureWorksAcrossStackallocAndPooledPayloadLengthBoundaries(int payloadLength)
   {
      var key = Encoding.UTF8.GetBytes("boundary-key");
      var topic = "beskar/flags/prod/flag/boundary";
      var topicUtf8 = Encoding.UTF8.GetBytes(topic);
      var payload = new byte[payloadLength];

      for (var i = 0; i < payload.Length; i++)
      {
         payload[i] = (byte)(i * 31);
      }

      var sig = new byte[MqttFlagSignature.SignatureUtf8Length];
      MqttFlagSignature.WriteSignatureUtf8(topicUtf8, payload, key, sig);

      await Assert.That(MqttFlagSignature.VerifySignature(topic.AsSpan(), payload, sig, key)).IsTrue();

      if (payloadLength > 0)
      {
         payload[payloadLength - 1] ^= 0x01;
         await Assert.That(MqttFlagSignature.VerifySignature(topic.AsSpan(), payload, sig, key)).IsFalse();
      }
   }

   [Test]
   [Arguments(10)]
   [Arguments(255)]
   [Arguments(256)]
   [Arguments(257)]
   [Arguments(600)]
   public async Task SignatureWorksAcrossStackallocAndPooledTopicLengthBoundaries(int suffixLength)
   {
      var key = Encoding.UTF8.GetBytes("topic-boundary-key");
      var topic = "beskar/flags/prod/flag/" + new string('k', suffixLength);
      var topicUtf8 = Encoding.UTF8.GetBytes(topic);
      var payload = "{\"ok\":true}"u8.ToArray();

      var sig = new byte[MqttFlagSignature.SignatureUtf8Length];
      MqttFlagSignature.WriteSignatureUtf8(topicUtf8, payload, key, sig);

      await Assert.That(MqttFlagSignature.VerifySignature(topic.AsSpan(), payload, sig, key)).IsTrue();
      await Assert.That(MqttFlagSignature.VerifySignature((topic + "x").AsSpan(), payload, sig, key)).IsFalse();
   }

   [Test]
   [Arguments("beskar/flags/prod/flag/a", "beskar/flags/prod/flag/b", "payload", "payload")]
   [Arguments("beskar/flags/prod/flag/a", "beskar/flags/staging/flag/a", "payload", "payload")]
   [Arguments("ab", "a", "c", "bc")]
   [Arguments("a", "ab", "bc", "c")]
   [Arguments("beskar/flags/prod/flag/a", "beskar/flags/prod/flag/a", "true", "false")]
   [Arguments("beskar/flags/prod/flag/a", "beskar/flags/prod/flag/a", "", " ")]
   public async Task TopicBoundHmacPreventsCrossTopicReplayAndConcatenationCollisions(
      string signedTopic,
      string verifyTopic,
      string signedPayload,
      string verifyPayload)
   {
      var key = Encoding.UTF8.GetBytes("binding-secret");
      var sig = new byte[MqttFlagSignature.SignatureUtf8Length];

      MqttFlagSignature.WriteSignatureUtf8(
         Encoding.UTF8.GetBytes(signedTopic),
         Encoding.UTF8.GetBytes(signedPayload),
         key,
         sig);

      var verified = MqttFlagSignature.VerifySignature(
         verifyTopic.AsSpan(),
         Encoding.UTF8.GetBytes(verifyPayload),
         sig,
         key);

      await Assert.That(verified).IsFalse();
   }

   [Test]
   [Arguments(0)]
   [Arguments(3)]
   [Arguments(6)]
   [Arguments(7)]
   [Arguments(38)]
   [Arguments(70)]
   public async Task VerifySignatureRejectsSingleByteTamperAtEveryPosition(int tamperIndex)
   {
      var key = Encoding.UTF8.GetBytes("tamper-secret");
      var topic = "beskar/flags/sec/flag/item";
      var payload = "{\"enabled\":true}"u8.ToArray();
      var sig = new byte[MqttFlagSignature.SignatureUtf8Length];

      MqttFlagSignature.WriteSignatureUtf8(Encoding.UTF8.GetBytes(topic), payload, key, sig);
      sig[tamperIndex] = sig[tamperIndex] == (byte)'0' ? (byte)'1' : (byte)'0';

      await Assert.That(MqttFlagSignature.VerifySignature(topic.AsSpan(), payload, sig, key)).IsFalse();
   }

   [Test]
   [Arguments("")]
   [Arguments("sha256=")]
   [Arguments("sha256=deadbeef")]
   [Arguments("SHA256=0000000000000000000000000000000000000000000000000000000000000000")]
   [Arguments("sha512=0000000000000000000000000000000000000000000000000000000000000000")]
   [Arguments("sha256=0000000000000000000000000000000000000000000000000000000000000000extra")]
   public async Task VerifySignatureRejectsMalformedLengthAndPrefix(string candidate)
   {
      var key = Encoding.UTF8.GetBytes("prefix-secret");
      var topic = "beskar/flags/sec/flag/item";
      var payload = "{}"u8.ToArray();

      await Assert.That(MqttFlagSignature.VerifySignature(topic.AsSpan(), payload, Encoding.UTF8.GetBytes(candidate), key)).IsFalse();
   }

   [Test]
   public async Task VerifySignatureRejectsUppercaseHexAndDifferentKey()
   {
      var keyA = Encoding.UTF8.GetBytes("key-alpha");
      var keyB = Encoding.UTF8.GetBytes("key-beta");
      var topic = "beskar/flags/sec/flag/item";
      var payload = "{\"v\":1}"u8.ToArray();
      var sig = new byte[MqttFlagSignature.SignatureUtf8Length];

      MqttFlagSignature.WriteSignatureUtf8(Encoding.UTF8.GetBytes(topic), payload, keyA, sig);

      var upperHex = Encoding.UTF8.GetBytes("sha256=" + Encoding.UTF8.GetString(sig[7..]).ToUpperInvariant());

      await Assert.That(MqttFlagSignature.VerifySignature(topic.AsSpan(), payload, sig, keyB)).IsFalse();
      await Assert.That(MqttFlagSignature.VerifySignature(topic.AsSpan(), payload, upperHex, keyA)).IsFalse();
   }

   [Test]
   [Arguments("x-beskar-signature", "x-beskar-signature", true)]
   [Arguments("X-BESKAR-SIGNATURE", "x-beskar-signature", true)]
   [Arguments("X-Beskar-Signature", "x-beskar-signature", true)]
   [Arguments("x-beskar-signature", "X-BESKAR-SIGNATURE", true)]
   [Arguments("x-other-header", "x-beskar-signature", false)]
   [Arguments("x-beskar-sig", "x-beskar-signature", false)]
   public async Task TryGetUserPropertyMatchesHeaderNamesAsciiCaseInsensitively(
      string headerKey,
      string lookupKey,
      bool expectedFound)
   {
      var raw = EncodeUserProperties([(headerKey, "val-123")]);
      var props = UserPropertyCollection.Create(raw);

      var found = MqttFlagSignature.TryGetUserPropertyString(props, Encoding.UTF8.GetBytes(lookupKey), out var value);

      await Assert.That(found).IsEqualTo(expectedFound);

      if (expectedFound)
      {
         await Assert.That(value).IsEqualTo("val-123");
      }
   }

   [Test]
   public async Task TryGetUserPropertyDetectsDuplicatesAndHandlesEmptyLookupKey()
   {
      var raw = EncodeUserProperties([("x-beskar-signature", "first"), ("X-BESKAR-SIGNATURE", "second")]);
      var props = UserPropertyCollection.Create(raw);

      var foundDup = MqttFlagSignature.TryGetUserPropertyValue(props, "x-beskar-signature"u8, out _, out var isDuplicate);
      var foundEmpty = MqttFlagSignature.TryGetUserPropertyValue(props, [], out _, out var isEmptyDup);

      await Assert.That(foundDup).IsFalse();
      await Assert.That(isDuplicate).IsTrue();
      await Assert.That(foundEmpty).IsFalse();
      await Assert.That(isEmptyDup).IsFalse();
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(32)]
   [Arguments(64)]
   [Arguments(65)]
   [Arguments(128)]
   public async Task SignatureWorksAcrossHmacBlockSizeKeyLengths(int keyLength)
   {
      var key = new byte[keyLength];

      for (var i = 0; i < key.Length; i++)
      {
         key[i] = (byte)(0xA5 ^ i);
      }

      var topic = "beskar/flags/prod/flag/key-length";
      var payload = "{\"enabled\":true}"u8.ToArray();
      var sig = new byte[MqttFlagSignature.SignatureUtf8Length];

      MqttFlagSignature.WriteSignatureUtf8(Encoding.UTF8.GetBytes(topic), payload, key, sig);

      await Assert.That(MqttFlagSignature.VerifySignature(topic.AsSpan(), payload, sig, key)).IsTrue();
   }

   [Test]
   [Arguments(1)]
   [Arguments(2)]
   [Arguments(3)]
   [Arguments(7)]
   [Arguments(100)]
   public async Task TryGetUserPropertyHandlesMultiSegmentSequencesNonUserPropertiesAndDuplicates(int chunkSize)
   {
      var singleTargetRaw = EncodeUserProperties(
         [
            ("flag.node", "node-1"),
            ("flag.actor", "alice"),
            ("X-Custom-Sig", "sha256=abc123"),
            ("flag.reason", "rollout")
         ],
         includePayloadFormatProperty: true);

      var sequence = ChunkedByteSegment.CreateSequence(singleTargetRaw, chunkSize);
      var props = UserPropertyCollection.Create(sequence);

      var found = MqttFlagSignature.TryGetUserPropertyValue(props, "x-custom-sig"u8, out var raw, out var isDuplicate);
      await Assert.That(found).IsTrue();
      await Assert.That(isDuplicate).IsFalse();
      await Assert.That(Encoding.UTF8.GetString(raw.Span)).IsEqualTo("sha256=abc123");

      var mismatchFound = MqttFlagSignature.TryGetUserPropertyValue(props, "x-custom-xyz"u8, out _, out var mismatchDup);
      await Assert.That(mismatchFound).IsFalse();
      await Assert.That(mismatchDup).IsFalse();

      var dupRaw = EncodeUserProperties(
         [
            ("X-Custom-Sig", "sha256=abc123"),
            ("x-custom-sig", "sha256=def456")
         ],
         includePayloadFormatProperty: true);

      var dupProps = UserPropertyCollection.Create(ChunkedByteSegment.CreateSequence(dupRaw, chunkSize));
      var strFound = MqttFlagSignature.TryGetUserPropertyString(dupProps, "x-custom-sig"u8, out var strVal);

      await Assert.That(strFound).IsFalse();
      await Assert.That(strVal).IsNull();
   }

   private static byte[] EncodeUserProperties(
      (string Key, string Value)[] entries,
      bool includePayloadFormatProperty = false)
   {
      var buffer = new List<byte>();

      if (includePayloadFormatProperty)
      {
         buffer.Add((byte)PropertyIdentifier.PayloadFormatIndicator);
         buffer.Add(1);
      }

      Span<byte> lenBytes = stackalloc byte[2];

      foreach (var (key, value) in entries)
      {
         var keyUtf8 = Encoding.UTF8.GetBytes(key);
         var valueUtf8 = Encoding.UTF8.GetBytes(value);

         buffer.Add((byte)PropertyIdentifier.UserProperty);

         BinaryPrimitives.WriteUInt16BigEndian(lenBytes, (ushort)keyUtf8.Length);
         buffer.Add(lenBytes[0]);
         buffer.Add(lenBytes[1]);
         buffer.AddRange(keyUtf8);

         BinaryPrimitives.WriteUInt16BigEndian(lenBytes, (ushort)valueUtf8.Length);
         buffer.Add(lenBytes[0]);
         buffer.Add(lenBytes[1]);
         buffer.AddRange(valueUtf8);
      }

      return [.. buffer];
   }
}
