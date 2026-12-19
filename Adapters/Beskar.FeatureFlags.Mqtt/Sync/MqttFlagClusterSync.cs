using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Mqtt.Options;
using Beskar.FeatureFlags.Mqtt.Security;
using Beskar.FeatureFlags.Serialization;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Common.Handlers.Contexts;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;

namespace Beskar.FeatureFlags.Mqtt.Sync;

/// <summary>
/// Sub-millisecond cluster synchronizer replicating feature flags, rollouts, deletions, and kill switches over retained MQTT v5.0 topics.
/// </summary>
public sealed class MqttFlagClusterSync : IFlagChangeObserver, IAsyncDisposable, IDisposable
{
   private static readonly byte[] JsonContentTypeUtf8 = "application/json"u8.ToArray();
   private static readonly byte[] HeaderNodeUtf8 = "flag.node"u8.ToArray();
   private static readonly byte[] HeaderActorUtf8 = "flag.actor"u8.ToArray();
   private static readonly byte[] HeaderReasonUtf8 = "flag.reason"u8.ToArray();

   private readonly IMqttClient _client;
   private readonly IMutableFlagStore _store;
   private readonly MqttFlagSyncOptions _options;
   private readonly byte[]? _hmacKey;
   private readonly byte[] _signatureHeaderUtf8;

   private readonly string _namespace;
   private readonly string _flagTopicPrefix;
   private readonly string _globalKillTopic;
   private readonly string _wildcardFilter;
   private readonly Lock _stateLock = new();
   private readonly Lock _keyLock = new();

   private readonly SemaphoreSlim _startGate = new(1, 1);
   private readonly HashSet<string> _knownPublishedKeys = new(StringComparer.Ordinal);

   private IAsyncDisposable? _subscription;
   private long _lastGlobalKillVersion = -1;
   private long _totalPublished;
   private long _totalApplied;
   private long _totalRejected;
   private int _disposed;

   /// <summary>Initializes a new <see cref="MqttFlagClusterSync"/>.</summary>
   public MqttFlagClusterSync(
      IMqttClient client,
      IMutableFlagStore store,
      MqttFlagSyncOptions? options = null)
   {
      ArgumentNullException.ThrowIfNull(client);
      ArgumentNullException.ThrowIfNull(store);

      _client = client;
      _store = store;
      _options = options ?? new MqttFlagSyncOptions();

      ArgumentException.ThrowIfNullOrWhiteSpace(_options.TopicPrefix);
      ArgumentException.ThrowIfNullOrWhiteSpace(_options.Namespace);
      ArgumentException.ThrowIfNullOrWhiteSpace(_options.NodeId);

      var prefix = _options.TopicPrefix.TrimEnd('/');
      var ns = _options.Namespace.Trim('/');

      if (string.IsNullOrWhiteSpace(prefix))
      {
         throw new ArgumentException("TopicPrefix must contain at least one non-slash character.", nameof(options));
      }

      if (string.IsNullOrWhiteSpace(ns))
      {
         throw new ArgumentException("Namespace must contain at least one non-slash character.", nameof(options));
      }

      _namespace = ns;
      _flagTopicPrefix = $"{prefix}/{ns}/flag/";
      _globalKillTopic = $"{prefix}/{ns}/_global_kill";
      _wildcardFilter = $"{prefix}/{ns}/#";
      _signatureHeaderUtf8 = Encoding.UTF8.GetBytes(_options.SignatureHeaderName);

      if (!string.IsNullOrEmpty(_options.HmacSecret))
      {
         _hmacKey = Encoding.UTF8.GetBytes(_options.HmacSecret);
      }
   }

   /// <summary>Total retained flag updates published to the MQTT broker.</summary>
   public long TotalPublished => Volatile.Read(ref _totalPublished);

   /// <summary>Total remote flag updates applied from the MQTT broker.</summary>
   public long TotalApplied => Volatile.Read(ref _totalApplied);

   /// <summary>Total incoming messages rejected due to invalid HMAC signature or malformed payload.</summary>
   public long TotalRejected => Volatile.Read(ref _totalRejected);

   /// <summary>Starts subscribing to retained cluster flag topics (auto-hydrating all existing retained flags immediately).</summary>
   public async ValueTask StartAsync(CancellationToken ct = default)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      if (!_options.ApplyRemoteChanges)
      {
         return;
      }

      await _startGate.WaitAsync(ct).ConfigureAwait(false);

      try
      {
         ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

         lock (_stateLock)
         {
            if (_subscription is not null)
            {
               return;
            }
         }

         var token = await _client
            .SubscribeTopicAsync(_wildcardFilter, HandleIncomingMessageAsync, _options.QualityOfService, ct)
            .ConfigureAwait(false);

         var shouldDisposeToken = false;

         lock (_stateLock)
         {
            if (Volatile.Read(ref _disposed) != 0)
            {
               shouldDisposeToken = true;
            }
            else
            {
               _subscription = token;
            }
         }

         if (shouldDisposeToken)
         {
            await token.DisposeAsync().ConfigureAwait(false);
         }
      }
      finally
      {
         _startGate.Release();
      }
   }

   /// <summary>Publishes every flag currently in the local store matching this namespace as a retained MQTT v5.0 message.</summary>
   public async ValueTask PublishFullSnapshotAsync(FlagMutationContext mutation = default, CancellationToken ct = default)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      var snapshot = _store.GetSnapshot();

      foreach (var pair in snapshot.Flags)
      {
         if (!string.Equals(pair.Value.Namespace, _namespace, StringComparison.Ordinal))
         {
            continue;
         }

         var payload = FlagJsonCodec.SerializeDefinition(pair.Value, indented: false);
         var topic = _flagTopicPrefix + pair.Key;

         await PublishRetainedAsync(topic, payload, mutation.Actor, mutation.Reason ?? "Snapshot sync", ct).ConfigureAwait(false);

         lock (_stateLock)
         {
            _knownPublishedKeys.Add(pair.Key);
         }
      }

      if (snapshot.GlobalKillSwitchActive)
      {
         var version = CurrentOrNextGlobalKillVersion();
         await PublishGlobalKillAsync(true, version, mutation.Actor, mutation.Reason, ct).ConfigureAwait(false);
      }
   }

   /// <inheritdoc />
   public async ValueTask OnFlagChangedAsync(FlagChangeEvent change, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0 || !_options.PublishLocalChanges)
      {
         return;
      }

      if (change.Source is not null && change.Source.StartsWith("mqtt:", StringComparison.Ordinal))
      {
         return;
      }

      switch (change.Kind)
      {
         case FlagChangeKind.Created:
         case FlagChangeKind.Updated:
         case FlagChangeKind.KillSwitchToggled:
            if (change.Current is not null
               && string.Equals(change.Current.Namespace, _namespace, StringComparison.Ordinal))
            {
               var payload = FlagJsonCodec.SerializeDefinition(change.Current, indented: false);
               var topic = _flagTopicPrefix + change.Current.Key;

               await PublishRetainedAsync(topic, payload, change.Actor, change.Reason, ct).ConfigureAwait(false);

               lock (_stateLock)
               {
                  _knownPublishedKeys.Add(change.Current.Key);
               }
            }

            break;

         case FlagChangeKind.Deleted:
            if (string.Equals(change.Namespace, _namespace, StringComparison.Ordinal))
            {
               await PublishRetainedAsync(_flagTopicPrefix + change.FlagKey, [], change.Actor, change.Reason, ct).ConfigureAwait(false);

               lock (_stateLock)
               {
                  _knownPublishedKeys.Remove(change.FlagKey);
               }
            }

            break;

         case FlagChangeKind.GlobalKillSwitchToggled:
         {
            var version = NextGlobalKillVersion();
            await PublishGlobalKillAsync(change.GlobalKillSwitchActive, version, change.Actor, change.Reason, ct).ConfigureAwait(false);
            break;
         }

         case FlagChangeKind.Reloaded:
            await PublishReloadedSnapshotAsync(change, ct).ConfigureAwait(false);
            break;
      }
   }

   /// <inheritdoc />
   public void Dispose()
      => DisposeAsync().AsTask().GetAwaiter().GetResult();

   /// <inheritdoc />
   public async ValueTask DisposeAsync()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      if (_store is IObservableFlagStore observable)
      {
         observable.RemoveObserver(this);
      }

      IAsyncDisposable? sub;

      lock (_stateLock)
      {
         sub = _subscription;
         _subscription = null;
      }

      if (sub is not null)
      {
         await sub.DisposeAsync().ConfigureAwait(false);
      }

      _startGate.Dispose();

      lock (_keyLock)
      {
         if (_hmacKey is not null)
         {
            CryptographicOperations.ZeroMemory(_hmacKey);
         }
      }
   }

   private async ValueTask PublishReloadedSnapshotAsync(FlagChangeEvent change, CancellationToken ct)
   {
      var snapshot = _store.GetSnapshot();
      var currentKeys = new HashSet<string>(StringComparer.Ordinal);
      List<string>? removedKeys = null;

      foreach (var pair in snapshot.Flags)
      {
         if (!string.Equals(pair.Value.Namespace, _namespace, StringComparison.Ordinal))
         {
            continue;
         }

         currentKeys.Add(pair.Key);

         var payload = FlagJsonCodec.SerializeDefinition(pair.Value, indented: false);
         var topic = _flagTopicPrefix + pair.Key;

         await PublishRetainedAsync(topic, payload, change.Actor, change.Reason ?? "Snapshot reload", ct).ConfigureAwait(false);
      }

      lock (_stateLock)
      {
         foreach (var existingKey in _knownPublishedKeys)
         {
            if (!currentKeys.Contains(existingKey))
            {
               removedKeys ??= [];
               removedKeys.Add(existingKey);
            }
         }

         _knownPublishedKeys.Clear();

         foreach (var key in currentKeys)
         {
            _knownPublishedKeys.Add(key);
         }
      }

      if (removedKeys is not null)
      {
         for (var i = 0; i < removedKeys.Count; i++)
         {
            await PublishRetainedAsync(_flagTopicPrefix + removedKeys[i], [], change.Actor, change.Reason ?? "Snapshot reload", ct).ConfigureAwait(false);
         }
      }

      var version = NextGlobalKillVersion();
      await PublishGlobalKillAsync(change.GlobalKillSwitchActive, version, change.Actor, change.Reason ?? "Snapshot reload", ct).ConfigureAwait(false);
   }

   private long NextGlobalKillVersion()
   {
      var nowMicros = (DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch).Ticks / 10L;

      lock (_stateLock)
      {
         var next = Math.Max(nowMicros, _lastGlobalKillVersion + 1L);
         _lastGlobalKillVersion = next;
         return next;
      }
   }

   private long CurrentOrNextGlobalKillVersion()
   {
      lock (_stateLock)
      {
         if (_lastGlobalKillVersion > 0)
         {
            return _lastGlobalKillVersion;
         }
      }

      return NextGlobalKillVersion();
   }

   private async ValueTask PublishGlobalKillAsync(
      bool active,
      long version,
      string? actor,
      string? reason,
      CancellationToken ct)
   {
      var json = string.Create(
         CultureInfo.InvariantCulture,
         $"{{\"active\":{(active ? "true" : "false")},\"version\":{version}}}");

      var payload = Encoding.UTF8.GetBytes(json);

      await PublishRetainedAsync(_globalKillTopic, payload, actor, reason, ct).ConfigureAwait(false);
   }

   private async ValueTask PublishRetainedAsync(
      string topic,
      byte[] payloadBytes,
      string? actor,
      string? reason,
      CancellationToken ct)
   {
      var topicUtf8 = Encoding.UTF8.GetBytes(topic);
      var options = new PublishOptions(256)
      {
         TopicUtf8Bytes = topicUtf8,
         Payload = payloadBytes.Length == 0 ? ReadOnlySequence<byte>.Empty : new ReadOnlySequence<byte>(payloadBytes),
         QualityOfService = _options.QualityOfService,
         Retain = true,
         PayloadFormat = PayloadFormat.CharacterData,
         ContentTypeUtf8Bytes = JsonContentTypeUtf8
      };

      options.UserProperties.Add(HeaderNodeUtf8, Encoding.UTF8.GetBytes(_options.NodeId));

      if (!string.IsNullOrEmpty(actor))
      {
         options.UserProperties.Add(HeaderActorUtf8, Encoding.UTF8.GetBytes(actor));
      }

      if (!string.IsNullOrEmpty(reason))
      {
         options.UserProperties.Add(HeaderReasonUtf8, Encoding.UTF8.GetBytes(reason));
      }

      AppendSignatureIfConfigured(options, topicUtf8, payloadBytes);

      var result = await _client.PublishAsync(options, ct).ConfigureAwait(false);

      if (result.Failed || result.Success.ReasonCode >= PubAckReasonCode.UnspecifiedError)
      {
         throw new InvalidOperationException(
            string.Create(CultureInfo.InvariantCulture, $"Failed to publish retained flag update to '{topic}'."));
      }

      Interlocked.Increment(ref _totalPublished);
   }

   private void AppendSignatureIfConfigured(
      PublishOptions options,
      ReadOnlySpan<byte> topicUtf8,
      ReadOnlySpan<byte> payloadUtf8)
   {
      if (_hmacKey is null)
      {
         return;
      }

      Span<byte> sig = stackalloc byte[MqttFlagSignature.SignatureUtf8Length];

      try
      {
         lock (_keyLock)
         {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            MqttFlagSignature.WriteSignatureUtf8(topicUtf8, payloadUtf8, _hmacKey, sig);
         }

         options.UserProperties.Add(_signatureHeaderUtf8, sig);
      }
      finally
      {
         CryptographicOperations.ZeroMemory(sig);
      }
   }

   private async ValueTask HandleIncomingMessageAsync(MessageReceiveContext context, CancellationToken ct)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      var message = context.Message;

      if (_hmacKey is not null)
      {
         if (!MqttFlagSignature.TryGetUserPropertyValue(
            message.UserProperties,
            _signatureHeaderUtf8,
            out var candidateSig,
            out var isDuplicate))
         {
            Reject(
               context,
               message.Topic,
               isDuplicate ? "Duplicate HMAC signature header." : "Missing required HMAC signature header.");
            return;
         }

         bool valid;

         lock (_keyLock)
         {
            if (Volatile.Read(ref _disposed) != 0)
            {
               return;
            }

            valid = MqttFlagSignature.VerifySignature(
               message.Topic.AsSpan(),
               message.Payload.Span,
               candidateSig.Span,
               _hmacKey);
         }

         if (!valid)
         {
            Reject(context, message.Topic, "Invalid HMAC-SHA256 signature on incoming flag update.");
            return;
         }
      }

      if (MqttFlagSignature.TryGetUserPropertyString(message.UserProperties, HeaderNodeUtf8, out var originNode)
         && string.Equals(originNode, _options.NodeId, StringComparison.Ordinal))
      {
         return;
      }

      MqttFlagSignature.TryGetUserPropertyString(message.UserProperties, HeaderActorUtf8, out var actor);
      MqttFlagSignature.TryGetUserPropertyString(message.UserProperties, HeaderReasonUtf8, out var reason);

      var source = string.IsNullOrEmpty(originNode) ? "mqtt:remote" : $"mqtt:{originNode}";
      var mutation = new FlagMutationContext(Actor: actor, Reason: reason, Source: source);

      if (string.Equals(message.Topic, _globalKillTopic, StringComparison.Ordinal))
      {
         if (TryParseGlobalKillPayload(message.Payload.Span, out var active, out var incomingVersion))
         {
            var isDuplicateNoOp = false;

            lock (_stateLock)
            {
               if (incomingVersion >= 0 && incomingVersion < _lastGlobalKillVersion)
               {
                  return;
               }

               if (incomingVersion >= 0
                  && incomingVersion == _lastGlobalKillVersion
                  && active == _store.GetSnapshot().GlobalKillSwitchActive)
               {
                  isDuplicateNoOp = true;
               }
               else if (incomingVersion > _lastGlobalKillVersion)
               {
                  _lastGlobalKillVersion = incomingVersion;
               }
            }

            if (isDuplicateNoOp)
            {
               return;
            }

            await _store.SetGlobalKillSwitchAsync(active, mutation, ct).ConfigureAwait(false);
            Interlocked.Increment(ref _totalApplied);
         }
         else
         {
            Reject(context, message.Topic, "Malformed global kill-switch payload.");
         }

         return;
      }

      if (!message.Topic.StartsWith(_flagTopicPrefix, StringComparison.Ordinal))
      {
         return;
      }

      var flagKey = message.Topic[_flagTopicPrefix.Length..];

      if (string.IsNullOrWhiteSpace(flagKey))
      {
         return;
      }

      if (message.Payload.IsEmpty)
      {
         await _store.RemoveAsync(flagKey, mutation, ct).ConfigureAwait(false);
         Interlocked.Increment(ref _totalApplied);
         return;
      }

      if (!FlagJsonCodec.TryDeserializeDefinition(message.Payload.Span, out var incoming) || incoming is null)
      {
         Reject(context, message.Topic, "Malformed flag JSON payload.");
         return;
      }

      if (!string.Equals(incoming.Key, flagKey, StringComparison.Ordinal))
      {
         Reject(context, message.Topic, "Flag payload key does not match MQTT topic key.");
         return;
      }

      if (!string.Equals(incoming.Namespace, _namespace, StringComparison.Ordinal))
      {
         Reject(context, message.Topic, "Flag payload namespace does not match configured sync namespace.");
         return;
      }

      if (_store.TryGet(incoming.Key, out var existing) && existing is not null)
      {
         if (incoming.Version < existing.Version)
         {
            return;
         }

         if (incoming.Version == existing.Version && AreDefinitionsEquivalent(existing, incoming))
         {
            return;
         }
      }

      await _store.SetAsync(incoming, mutation, ct).ConfigureAwait(false);
      Interlocked.Increment(ref _totalApplied);
   }

   private static bool AreDefinitionsEquivalent(FlagDefinition left, FlagDefinition right)
   {
      var normalizedLeft = FlagJsonCodec.SerializeDefinition(
         left.WithStamp(0, DateTimeOffset.UnixEpoch, null),
         indented: false);

      var normalizedRight = FlagJsonCodec.SerializeDefinition(
         right.WithStamp(0, DateTimeOffset.UnixEpoch, null),
         indented: false);

      return normalizedLeft.AsSpan().SequenceEqual(normalizedRight);
   }

   private void Reject(MessageReceiveContext context, string topic, string detail)
   {
      Interlocked.Increment(ref _totalRejected);
      context.ReasonCode = PubAckReasonCode.NotAuthorized;
      _options.OnRejectedMessage?.Invoke(topic, detail);
   }

   private static bool TryParseGlobalKillPayload(ReadOnlySpan<byte> payload, out bool active, out long version)
   {
      active = false;
      version = -1;

      if (payload.IsEmpty)
      {
         return false;
      }

      try
      {
         var reader = new Utf8JsonReader(payload);

         if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
         {
            return false;
         }

         var foundActive = false;

         while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
         {
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
               continue;
            }

            if (reader.ValueTextEquals("active"u8))
            {
               reader.Read();

               if (reader.TokenType is JsonTokenType.True or JsonTokenType.False)
               {
                  active = reader.TokenType == JsonTokenType.True;
                  foundActive = true;
               }
            }
            else if (reader.ValueTextEquals("version"u8))
            {
               reader.Read();

               if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var parsedVersion))
               {
                  version = parsedVersion;
               }
            }
            else
            {
               reader.Read();
               reader.Skip();
            }
         }

         return foundActive;
      }
      catch (JsonException)
      {
         return false;
      }
   }
}
