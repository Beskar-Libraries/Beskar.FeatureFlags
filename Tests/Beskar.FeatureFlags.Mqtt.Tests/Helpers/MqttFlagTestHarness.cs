using System.Net;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Memory.Extensions;

namespace Beskar.FeatureFlags.Mqtt.Tests.Helpers;

internal sealed class MqttFlagTestHarness : IAsyncDisposable
{
   private readonly List<IMqttClient> _clients = [];
   private readonly EndPoint _endPoint;
   private readonly bool _useTcp;

   public MqttServer Server { get; }

   private MqttFlagTestHarness(MqttServer server, EndPoint endPoint, bool useTcp)
   {
      Server = server;
      _endPoint = endPoint;
      _useTcp = useTcp;
   }

   public static async Task<MqttFlagTestHarness> StartMemoryAsync()
   {
      var endPoint = new MemoryEndPoint($"beskar-ff-mqtt-{Guid.NewGuid():N}");
      var server = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      var started = await server.StartAsync();

      if (started.Failed)
      {
         throw new InvalidOperationException($"Failed to start memory MQTT server: {started.Error.Detail}");
      }

      return new MqttFlagTestHarness(server, endPoint, useTcp: false);
   }

   public static async Task<MqttFlagTestHarness> StartTcpAsync()
   {
      var server = MqttServerFactory.CreateBuilder()
         .UseTcp(new IPEndPoint(IPAddress.Loopback, 0))
         .WithDefaultClientIdGenerator()
         .Build();

      var started = await server.StartAsync();

      if (started.Failed)
      {
         throw new InvalidOperationException($"Failed to start TCP MQTT server: {started.Error.Detail}");
      }

      var localEndPoint = (IPEndPoint)server.Listeners[0].LocalAddress;

      return new MqttFlagTestHarness(server, localEndPoint, useTcp: true);
   }

   public async Task<IMqttClient> ConnectClientAsync(string clientId)
   {
      var client = _useTcp
         ? MqttClientFactory.CreateTcp()
         : MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      var options = new ConnectOptionsBuilder(_endPoint)
         .WithClientId(clientId)
         .WithProtocolVersion(MqttProtocolVersion.V50)
         .WithCleanSession(true)
         .WithTimeout(TimeSpan.FromSeconds(5))
         .Build();

      var result = await client.ConnectAsync(options);

      if (result.Failed)
      {
         await client.DisposeAsync();
         throw new InvalidOperationException($"Client '{clientId}' failed to connect: {result.Error.Detail}");
      }

      _clients.Add(client);
      return client;
   }

   public async ValueTask DisposeAsync()
   {
      for (var i = 0; i < _clients.Count; i++)
      {
         try
         {
            if (_clients[i].IsConnected)
            {
               await _clients[i].DisconnectAsync(new DisconnectOptions());
            }
         }
         catch
         {
         }

         await _clients[i].DisposeAsync();
      }

      _clients.Clear();

      await Server.StopAsync();
      await Server.DisposeAsync();
   }
}
