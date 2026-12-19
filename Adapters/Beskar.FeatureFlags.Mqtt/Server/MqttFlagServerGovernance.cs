using System.Security.Cryptography;
using System.Text;
using Beskar.FeatureFlags.Mqtt.Security;
using Beskar.Mqtt.Common.Matching;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Mqtt.Server.Contexts;

namespace Beskar.FeatureFlags.Mqtt.Server;

/// <summary>
/// Broker-side MQTT interceptor enforcing topic-bound HMAC-SHA256 signatures on flag updates before retained topics can be mutated.
/// </summary>
public sealed class MqttFlagServerGovernance : IDisposable
{
   private readonly string _topicFilter;
   private readonly byte[] _hmacKey;
   private readonly byte[] _signatureHeaderUtf8;
   private readonly IDisposable _registration;
   private readonly Lock _keyLock = new();

   private long _totalAllowed;
   private long _totalBlocked;
   private int _disposed;

   /// <summary>Attaches broker-side HMAC verification on all flag topics under <paramref name="topicPrefix"/>.</summary>
   public MqttFlagServerGovernance(
      MqttServer server,
      string hmacSecret,
      string topicPrefix = "beskar/flags",
      string signatureHeaderName = "x-beskar-signature")
   {
      ArgumentNullException.ThrowIfNull(server);
      ArgumentException.ThrowIfNullOrWhiteSpace(hmacSecret);

      _topicFilter = $"{topicPrefix.TrimEnd('/')}/#";
      _hmacKey = Encoding.UTF8.GetBytes(hmacSecret);
      _signatureHeaderUtf8 = Encoding.UTF8.GetBytes(signatureHeaderName);

      _registration = server.Events.OnPublishIntercept.Add(HandleInterceptAsync);
   }

   /// <summary>Total flag publications permitted by broker governance.</summary>
   public long TotalAllowed => Volatile.Read(ref _totalAllowed);

   /// <summary>Total unauthorized or tampered flag publications blocked by broker governance.</summary>
   public long TotalBlocked => Volatile.Read(ref _totalBlocked);

   /// <inheritdoc />
   public void Dispose()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      _registration.Dispose();

      lock (_keyLock)
      {
         CryptographicOperations.ZeroMemory(_hmacKey);
      }
   }

   private ValueTask HandleInterceptAsync(MqttPublishInterceptContext context, CancellationToken ct)
   {
      if (context.IsBlocked || Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.CompletedTask;
      }

      var msg = context.PublishMessage;

      if (!MqttTopicMatcher.IsMatch(_topicFilter.AsSpan(), msg.Topic.AsSpan()))
      {
         return ValueTask.CompletedTask;
      }

      if (!MqttFlagSignature.TryGetUserPropertyValue(msg.UserProperties, _signatureHeaderUtf8, out var sig, out _))
      {
         Interlocked.Increment(ref _totalBlocked);
         context.Block((byte)PubAckReasonCode.NotAuthorized);
         return ValueTask.CompletedTask;
      }

      bool valid;

      lock (_keyLock)
      {
         if (Volatile.Read(ref _disposed) != 0)
         {
            return ValueTask.CompletedTask;
         }

         valid = MqttFlagSignature.VerifySignature(msg.Topic.AsSpan(), msg.Payload.Span, sig.Span, _hmacKey);
      }

      if (!valid)
      {
         Interlocked.Increment(ref _totalBlocked);
         context.Block((byte)PubAckReasonCode.NotAuthorized);
         return ValueTask.CompletedTask;
      }

      Interlocked.Increment(ref _totalAllowed);
      return ValueTask.CompletedTask;
   }
}
