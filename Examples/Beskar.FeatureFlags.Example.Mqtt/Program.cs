using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Example.Mqtt;
using Beskar.FeatureFlags.Mqtt.Options;
using Beskar.FeatureFlags.Mqtt.Server;
using Beskar.FeatureFlags.Mqtt.Sync;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Memory.Extensions;

Console.WriteLine("=== Beskar.FeatureFlags MQTT v5.0 Cluster Sync Example ===");
Console.WriteLine();

const string clusterSecret = "beskar-edge-hmac-secret";
var endPoint = new MemoryEndPoint($"beskar-ff-mqtt-ex-{Guid.NewGuid():N}");

var broker = MqttServerFactory.CreateBuilder()
   .UseMemory(endPoint)
   .WithDefaultClientIdGenerator()
   .Build();

await broker.StartAsync();

using var governance = new MqttFlagServerGovernance(broker, clusterSecret);

var clientA = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
var clientB = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
var clientLate = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
var attacker = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

await clientA.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("node-a").WithProtocolVersion(MqttProtocolVersion.V50).Build());
await clientB.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("node-b").WithProtocolVersion(MqttProtocolVersion.V50).Build());
await attacker.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rogue-client").WithProtocolVersion(MqttProtocolVersion.V50).Build());

var storeA = new InMemoryFlagStore(name: "node-a");
var hubB = new FlagChangeHub();
var storeB = new InMemoryFlagStore(observers: [hubB], name: "node-b");
var flagsB = EdgeClusterFlags.Create(new FlagEvaluator(storeB));

await using var syncA = new MqttFlagClusterSync(clientA, storeA, new MqttFlagSyncOptions
{
   NodeId = "node-a",
   Namespace = "cluster",
   HmacSecret = clusterSecret
});

await using var syncB = new MqttFlagClusterSync(clientB, storeB, new MqttFlagSyncOptions
{
   NodeId = "node-b",
   Namespace = "cluster",
   HmacSecret = clusterSecret
});

storeA.AddObserver(syncA);
storeB.AddObserver(syncB);

await syncA.StartAsync();
await syncB.StartAsync();

Console.WriteLine("[1] Node A updates flags -> replicated live to Node B over retained MQTT v5.0 topics...");

var receivedUpdate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
using var watchCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

var watchUpdate = Task.Run(async () =>
{
   await foreach (var evt in hubB.WatchAsync(EdgeClusterFlags.Keys.IsAiRoutingEnabled, watchCts.Token))
   {
      if (evt.Current?.Enabled == true)
      {
         receivedUpdate.TrySetResult();
         break;
      }
   }
});

while (hubB.SubscriberCount == 0)
{
   await Task.Yield();
}

await EdgeClusterFlags.Ops.SetCircuitBreakDurationAsync(storeA, TimeSpan.FromSeconds(10), FlagMutationContext.By("ops"));

var sw = Stopwatch.StartNew();
await EdgeClusterFlags.Ops.SetIsAiRoutingEnabledAsync(storeA, true, FlagMutationContext.By("ops", "Enable AI routing"));
await receivedUpdate.Task;
sw.Stop();
await watchUpdate;

Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"    Node B received IsAiRoutingEnabled={flagsB.IsAiRoutingEnabled()} in {sw.Elapsed.TotalMilliseconds:F3} ms!"));

Console.WriteLine();
Console.WriteLine("[2] Late-joining Node C connects and auto-hydrates all retained flags immediately...");

await clientLate.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("node-c-late").WithProtocolVersion(MqttProtocolVersion.V50).Build());

var hubC = new FlagChangeHub();
var storeC = new InMemoryFlagStore(observers: [hubC], name: "node-c");
var flagsC = EdgeClusterFlags.Create(new FlagEvaluator(storeC));

await using var syncC = new MqttFlagClusterSync(clientLate, storeC, new MqttFlagSyncOptions
{
   NodeId = "node-c",
   Namespace = "cluster",
   HmacSecret = clusterSecret
});

await syncC.StartAsync();

using (var hydrateCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
{
   while (storeC.GetSnapshot().Count < 2 && !hydrateCts.IsCancellationRequested)
   {
      await Task.Delay(5, hydrateCts.Token);
   }
}

Console.WriteLine($"    Node C auto-hydrated: IsAiRoutingEnabled={flagsC.IsAiRoutingEnabled()}, CircuitBreakDuration={flagsC.CircuitBreakDuration()}");

Console.WriteLine();
Console.WriteLine("[3] Rogue client attempts unsigned flag publish -> blocked by broker HMAC governance...");

var forgedPayload = Encoding.UTF8.GetBytes("""{"key":"edge.ai-routing","namespace":"cluster","valueKind":"Boolean","enabled":false,"fallthroughValue":{"k":"Boolean","v":true},"version":999}""");
var forgedResult = await attacker.PublishAsync(new PublishOptions(64)
{
   TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/flags/cluster/flag/edge.ai-routing"),
   Payload = new ReadOnlySequence<byte>(forgedPayload),
   QualityOfService = QualityOfServiceType.AtLeastOnce,
   Retain = true
});

Console.WriteLine($"    Forged publish ACK  : {forgedResult.Success.ReasonCode}");
Console.WriteLine($"    Broker governance   : Allowed={governance.TotalAllowed}, Blocked={governance.TotalBlocked}");
Console.WriteLine($"    Node B still intact : IsAiRoutingEnabled={flagsB.IsAiRoutingEnabled()}");

Console.WriteLine();
Console.WriteLine("[4] Node A engages instant kill switch -> broadcasts across cluster...");

var receivedKill = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var watchKill = Task.Run(async () =>
{
   await foreach (var evt in hubB.WatchAsync(EdgeClusterFlags.Keys.IsAiRoutingEnabled, watchCts.Token))
   {
      if (evt.Current?.KillSwitchActive == true)
      {
         receivedKill.TrySetResult();
         break;
      }
   }
});

while (hubB.SubscriberCount == 0)
{
   await Task.Yield();
}

var swKill = Stopwatch.StartNew();
await EdgeClusterFlags.Ops.KillIsAiRoutingEnabledAsync(storeA, true, FlagMutationContext.By("sre", "GPU overload"));
await receivedKill.Task;
swKill.Stop();
await watchKill;

var postKill = flagsB.EvaluateIsAiRoutingEnabled();
Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"    Kill switch propagated in {swKill.Elapsed.TotalMilliseconds:F3} ms -> Value={postKill.Value}, Reason={postKill.Reason}"));

await clientA.DisconnectAsync(new DisconnectOptions());
await clientB.DisconnectAsync(new DisconnectOptions());
await clientLate.DisconnectAsync(new DisconnectOptions());
await attacker.DisconnectAsync(new DisconnectOptions());
await clientA.DisposeAsync();
await clientB.DisposeAsync();
await clientLate.DisposeAsync();
await attacker.DisposeAsync();
await broker.StopAsync();
await broker.DisposeAsync();
