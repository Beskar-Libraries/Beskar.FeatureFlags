using Beskar.Mqtt.Protocol.Enums;

namespace Beskar.FeatureFlags.Mqtt.Options;

/// <summary>
/// Configuration options for <see cref="Sync.MqttFlagClusterSync"/> retained MQTT v5.0 cluster synchronization.
/// </summary>
public sealed class MqttFlagSyncOptions
{
   /// <summary>Root MQTT topic prefix (defaults to <c>beskar/flags</c>).</summary>
   public string TopicPrefix { get; set; } = "beskar/flags";

   /// <summary>Logical flag namespace synchronized over this channel (defaults to <c>default</c>).</summary>
   public string Namespace { get; set; } = "default";

   /// <summary>Unique identifier of the local cluster node used to prevent publish echo loops.</summary>
   public string NodeId { get; set; } = Guid.NewGuid().ToString("N")[..8];

   /// <summary>MQTT Quality of Service level for retained flag publications and subscriptions.</summary>
   public QualityOfServiceType QualityOfService { get; set; } = QualityOfServiceType.AtLeastOnce;

   /// <summary>Optional shared secret enabling topic-bound HMAC-SHA256 signing and verification.</summary>
   public string? HmacSecret { get; set; }

   /// <summary>MQTT 5.0 User Property name carrying the HMAC signature.</summary>
   public string SignatureHeaderName { get; set; } = "x-beskar-signature";

   /// <summary>Whether local store mutations are published as retained MQTT v5.0 updates.</summary>
   public bool PublishLocalChanges { get; set; } = true;

   /// <summary>Whether incoming remote MQTT updates are applied to the local mutable store.</summary>
   public bool ApplyRemoteChanges { get; set; } = true;

   /// <summary>Optional callback invoked when an incoming update fails signature verification or decoding.</summary>
   public Action<string, string>? OnRejectedMessage { get; set; }
}
