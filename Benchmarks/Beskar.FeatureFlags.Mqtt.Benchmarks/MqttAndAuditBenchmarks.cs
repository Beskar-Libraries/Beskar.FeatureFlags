using System.Net;
using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.DependencyInjection;
using Beskar.Audit.Sinks.DependencyInjection;
using Beskar.FeatureFlags.Audit.DependencyInjection;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.Mqtt.Options;
using Beskar.FeatureFlags.Mqtt.Security;
using Beskar.FeatureFlags.Mqtt.Server;
using Beskar.FeatureFlags.Mqtt.Sync;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Serialization;
using Beskar.FeatureFlags.Stores;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Memory.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Mqtt.Benchmarks;

[ShortRunJob]
[MemoryDiagnoser]
public class MqttAndAuditBenchmarks
{
   private const string Secret = "beskar-benchmark-hmac-secret-key";

   private byte[] _hmacKey = null!;
   private byte[] _topicUtf8 = null!;
   private string _topicString = null!;
   private byte[] _payloadUtf8 = null!;
   private byte[] _validSignature = null!;

   private MqttServer _memBroker = null!;
   private MqttFlagServerGovernance _memGov = null!;
   private IMqttClient _memClientA = null!;
   private IMqttClient _memClientB = null!;
   private InMemoryFlagStore _memStoreA = null!;
   private InMemoryFlagStore _memStoreB = null!;
   private MqttFlagClusterSync _memSyncA = null!;
   private MqttFlagClusterSync _memSyncB = null!;
   private BenchSignalObserver _memSignalB = null!;

   private MqttServer _tcpBroker = null!;
   private MqttFlagServerGovernance _tcpGov = null!;
   private IMqttClient _tcpClientA = null!;
   private IMqttClient _tcpClientB = null!;
   private InMemoryFlagStore _tcpStoreA = null!;
   private InMemoryFlagStore _tcpStoreB = null!;
   private MqttFlagClusterSync _tcpSyncA = null!;
   private MqttFlagClusterSync _tcpSyncB = null!;
   private BenchSignalObserver _tcpSignalB = null!;

   private ServiceProvider _auditProvider = null!;
   private IMutableFlagStore _auditedStore = null!;
   private FlagDefinition _baseDef = null!;
   private long _toggleCounter;

   [GlobalSetup]
   public void Setup()
   {
      _hmacKey = Encoding.UTF8.GetBytes(Secret);
      _topicString = "beskar/flags/prod/flag/checkout.express";
      _topicUtf8 = Encoding.UTF8.GetBytes(_topicString);
      _baseDef = FlagDefinition.CreateBoolean("checkout.express", true, @namespace: "prod");
      _payloadUtf8 = FlagJsonCodec.SerializeDefinition(_baseDef, indented: false);
      _validSignature = new byte[MqttFlagSignature.SignatureUtf8Length];

      MqttFlagSignature.WriteSignatureUtf8(_topicUtf8, _payloadUtf8, _hmacKey, _validSignature);

      SetupMemoryCluster().GetAwaiter().GetResult();
      SetupTcpCluster().GetAwaiter().GetResult();

      var services = new ServiceCollection();
      services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder)
         .AddNullSink();

      services.AddBeskarFeatureFlags()
         .UseBeskarAudit();

      _auditProvider = services.BuildServiceProvider();
      _auditedStore = _auditProvider.GetRequiredService<IMutableFlagStore>();
   }

   [GlobalCleanup]
   public void Cleanup()
   {
      CleanupCluster(_memSyncA, _memSyncB, _memClientA, _memClientB, _memGov, _memBroker).GetAwaiter().GetResult();
      CleanupCluster(_tcpSyncA, _tcpSyncB, _tcpClientA, _tcpClientB, _tcpGov, _tcpBroker).GetAwaiter().GetResult();
      _auditProvider.DisposeAsync().AsTask().GetAwaiter().GetResult();
   }

   [Benchmark]
   public int MqttHmacSignZeroAlloc()
   {
      Span<byte> sig = stackalloc byte[MqttFlagSignature.SignatureUtf8Length];
      MqttFlagSignature.WriteSignatureUtf8(_topicUtf8, _payloadUtf8, _hmacKey, sig);
      return sig[7];
   }

   [Benchmark]
   public bool MqttHmacVerifyZeroAlloc()
      => MqttFlagSignature.VerifySignature(_topicString.AsSpan(), _payloadUtf8, _validSignature, _hmacKey);

   [Benchmark]
   public async Task MqttEndToEndFlagPushMemoryHmac()
   {
      var next = Interlocked.Increment(ref _toggleCounter);
      var wait = _memSignalB.Arm();

      await _memStoreA.SetAsync(_baseDef.WithEnabled((next & 1) == 0), FlagMutationContext.By("bench")).ConfigureAwait(false);
      await wait.ConfigureAwait(false);
   }

   [Benchmark]
   public async Task MqttEndToEndFlagPushTcpHmac()
   {
      var next = Interlocked.Increment(ref _toggleCounter);
      var wait = _tcpSignalB.Arm();

      await _tcpStoreA.SetAsync(_baseDef.WithEnabled((next & 1) == 0), FlagMutationContext.By("bench")).ConfigureAwait(false);
      await wait.ConfigureAwait(false);
   }

   [Benchmark]
   public ValueTask<FlagDefinition> AuditedFlagUpdateWithSha256Chain()
   {
      var next = Interlocked.Increment(ref _toggleCounter);
      return _auditedStore.SetAsync(_baseDef.WithEnabled((next & 1) == 0), FlagMutationContext.By("bench", "benchmark"));
   }

   private async Task SetupMemoryCluster()
   {
      var endPoint = new MemoryEndPoint($"beskar-ff-bench-{Guid.NewGuid():N}");
      _memBroker = MqttServerFactory.CreateBuilder().UseMemory(endPoint).WithDefaultClientIdGenerator().Build();
      await _memBroker.StartAsync().ConfigureAwait(false);
      _memGov = new MqttFlagServerGovernance(_memBroker, Secret);

      _memClientA = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      _memClientB = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await _memClientA.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("bench-mem-a").WithProtocolVersion(MqttProtocolVersion.V50).Build()).ConfigureAwait(false);
      await _memClientB.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("bench-mem-b").WithProtocolVersion(MqttProtocolVersion.V50).Build()).ConfigureAwait(false);

      _memSignalB = new BenchSignalObserver();
      _memStoreA = new InMemoryFlagStore(name: "mem-a");
      _memStoreB = new InMemoryFlagStore(observers: [_memSignalB], name: "mem-b");

      _memSyncA = new MqttFlagClusterSync(_memClientA, _memStoreA, new MqttFlagSyncOptions { NodeId = "mem-a", Namespace = "prod", HmacSecret = Secret });
      _memSyncB = new MqttFlagClusterSync(_memClientB, _memStoreB, new MqttFlagSyncOptions { NodeId = "mem-b", Namespace = "prod", HmacSecret = Secret });

      _memStoreA.AddObserver(_memSyncA);
      _memStoreB.AddObserver(_memSyncB);

      await _memSyncA.StartAsync().ConfigureAwait(false);
      await _memSyncB.StartAsync().ConfigureAwait(false);
   }

   private async Task SetupTcpCluster()
   {
      _tcpBroker = MqttServerFactory.CreateBuilder().UseTcp(new IPEndPoint(IPAddress.Loopback, 0)).WithDefaultClientIdGenerator().Build();
      await _tcpBroker.StartAsync().ConfigureAwait(false);
      _tcpGov = new MqttFlagServerGovernance(_tcpBroker, Secret);

      var ep = (IPEndPoint)_tcpBroker.Listeners[0].LocalAddress;

      _tcpClientA = MqttClientFactory.CreateTcp();
      _tcpClientB = MqttClientFactory.CreateTcp();

      await _tcpClientA.ConnectAsync(new ConnectOptionsBuilder(ep).WithClientId("bench-tcp-a").WithProtocolVersion(MqttProtocolVersion.V50).Build()).ConfigureAwait(false);
      await _tcpClientB.ConnectAsync(new ConnectOptionsBuilder(ep).WithClientId("bench-tcp-b").WithProtocolVersion(MqttProtocolVersion.V50).Build()).ConfigureAwait(false);

      _tcpSignalB = new BenchSignalObserver();
      _tcpStoreA = new InMemoryFlagStore(name: "tcp-a");
      _tcpStoreB = new InMemoryFlagStore(observers: [_tcpSignalB], name: "tcp-b");

      _tcpSyncA = new MqttFlagClusterSync(_tcpClientA, _tcpStoreA, new MqttFlagSyncOptions { NodeId = "tcp-a", Namespace = "prod", HmacSecret = Secret });
      _tcpSyncB = new MqttFlagClusterSync(_tcpClientB, _tcpStoreB, new MqttFlagSyncOptions { NodeId = "tcp-b", Namespace = "prod", HmacSecret = Secret });

      _tcpStoreA.AddObserver(_tcpSyncA);
      _tcpStoreB.AddObserver(_tcpSyncB);

      await _tcpSyncA.StartAsync().ConfigureAwait(false);
      await _tcpSyncB.StartAsync().ConfigureAwait(false);
   }

   private static async Task CleanupCluster(
      MqttFlagClusterSync syncA,
      MqttFlagClusterSync syncB,
      IMqttClient clientA,
      IMqttClient clientB,
      MqttFlagServerGovernance gov,
      MqttServer broker)
   {
      await syncA.DisposeAsync().ConfigureAwait(false);
      await syncB.DisposeAsync().ConfigureAwait(false);

      if (clientA.IsConnected)
      {
         await clientA.DisconnectAsync(new DisconnectOptions()).ConfigureAwait(false);
      }

      if (clientB.IsConnected)
      {
         await clientB.DisconnectAsync(new DisconnectOptions()).ConfigureAwait(false);
      }

      await clientA.DisposeAsync().ConfigureAwait(false);
      await clientB.DisposeAsync().ConfigureAwait(false);

      gov.Dispose();
      await broker.StopAsync().ConfigureAwait(false);
      await broker.DisposeAsync().ConfigureAwait(false);
   }
}
