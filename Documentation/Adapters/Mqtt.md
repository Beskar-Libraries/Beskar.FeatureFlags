# MQTT Adapter (`Beskar.Mqtt` v5.0)

`Beskar.FeatureFlags.Mqtt` replicates flag updates, rollouts, deletions, and kill switches across cluster nodes in sub-millisecond time (~18 µs over `Memory`, ~67 µs over loopback TCP) using **retained MQTT v5.0 topics**.

## Topic Layout

| Topic | Payload | Behavior |
| :--- | :--- | :--- |
| `{prefix}/{namespace}/flag/{flagKey}` | Compact `FlagDefinition` JSON (`Retain = true`) | Live push to active nodes + instant auto-hydration for late-joining/reconnecting nodes. |
| `{prefix}/{namespace}/flag/{flagKey}` | Empty `0`-byte payload (`Retain = true`) | Standard MQTT retained tombstone; purges topic from broker and removes flag on peers. |
| `{prefix}/{namespace}/_global_kill` | `{"active":true|false,"version":N}` (`Retain = true`) | Cluster-wide emergency kill-switch broadcast. |

MQTT 5.0 User Properties carry `flag.node` (echo-loop protection), `flag.actor`, `flag.reason`, and optional `x-beskar-signature`. Incoming updates enforce monotonic versions (`incoming.Version >= existing.Version`).

## Client Sync Setup

```csharp
services.AddBeskarFeatureFlags()
   .UseEfCoreStore<BeskarFeatureFlagsDbContext>() // or InMemory / JsonFile
   .UseMqttClusterSync(mqttClient, o =>
   {
      o.TopicPrefix = "beskar/flags";
      o.Namespace = "prod";
      o.NodeId = Environment.MachineName;
      o.HmacSecret = clusterSecret;
   });

var sync = provider.GetRequiredService<MqttFlagClusterSync>();
await sync.StartAsync();
```

Works identically over `Beskar.Networking.Transports.Memory` (single-binary embedded broker) or TCP / QUIC / WebSockets / UDS across Docker or Kubernetes clusters.

## Broker-Side HMAC Governance

Attach `MqttFlagServerGovernance` directly to `MqttServer` to block unsigned or forged flag updates at the broker (`PubAckReasonCode.NotAuthorized`) before they can overwrite retained topics or reach any cluster node:

```csharp
using var governance = new MqttFlagServerGovernance(mqttServer, hmacSecret, topicPrefix: "beskar/flags");
```

Signatures bind `topicUtf8 + 0x00 + payloadUtf8` with HMAC-SHA256, verified via `CryptographicOperations.FixedTimeEquals`, with key material zeroed on `Dispose`.
