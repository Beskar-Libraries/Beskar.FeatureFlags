using System.Globalization;
using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Models;
using Beskar.Audit.DependencyInjection;
using Beskar.Audit.Integrity;
using Beskar.Audit.Sinks.DependencyInjection;
using Beskar.Audit.Sinks.Memory;
using Beskar.FeatureFlags.Audit.DependencyInjection;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Context;
using Beskar.FeatureFlags.EntityFrameworkCore.DependencyInjection;
using Beskar.FeatureFlags.EntityFrameworkCore.Stores;
using Beskar.FeatureFlags.Example.Audit;
using Beskar.FeatureFlags.Mqtt.DependencyInjection;
using Beskar.FeatureFlags.Mqtt.Sync;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Memory.Extensions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

Console.WriteLine("=== Beskar.FeatureFlags Full-Stack Example: EF Core + MQTT v5.0 + Beskar.Audit ===");
Console.WriteLine();

var tempDir = Path.Combine(Path.GetTempPath(), $"beskar-ff-ex-audit-{Guid.NewGuid():N}");
Directory.CreateDirectory(tempDir);
var dbPath = Path.Combine(tempDir, "security-flags.db");

var endPoint = new MemoryEndPoint($"beskar-ff-audit-ex-{Guid.NewGuid():N}");
var broker = MqttServerFactory.CreateBuilder()
   .UseMemory(endPoint)
   .WithDefaultClientIdGenerator()
   .Build();

await broker.StartAsync();

var mqttClient = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
await mqttClient.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("security-primary").WithProtocolVersion(MqttProtocolVersion.V50).Build());

try
{
   var services = new ServiceCollection();

   services.AddDbContextFactory<BeskarFeatureFlagsDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));

   services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder)
      .AddInMemorySink();

   services.AddBeskarFeatureFlags()
      .UseEfCoreStore<BeskarFeatureFlagsDbContext>()
      .AddFlagSet<SecurityFlags>()
      .UseBeskarAudit(o =>
      {
         o.MessageFormatter = change => change.Kind == FlagChangeKind.KillSwitchToggled
            ? string.Create(CultureInfo.InvariantCulture, $"[EMERGENCY] {change.Actor ?? "system"} toggled kill switch on '{change.FlagKey}': {change.Reason}")
            : null;
      })
      .UseMqttClusterSync(mqttClient, o =>
      {
         o.NodeId = "security-primary";
         o.Namespace = "prod";
         o.HmacSecret = "audit-cluster-hmac";
      });

   await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

   await using (var db = await provider.GetRequiredService<IDbContextFactory<BeskarFeatureFlagsDbContext>>().CreateDbContextAsync())
   {
      await db.Database.EnsureCreatedAsync();
   }

   var store = provider.GetRequiredService<EfCoreFlagStore<BeskarFeatureFlagsDbContext>>();
   var sync = provider.GetRequiredService<MqttFlagClusterSync>();
   var flags = provider.GetRequiredService<SecurityFlags>();
   var auditSink = provider.GetRequiredService<InMemoryAuditSink>();

   await store.InitializeAsync();
   await sync.StartAsync();

   Console.WriteLine("[1] Performing audited flag lifecycle operations (persisted to SQLite + broadcast over MQTT v5.0)...");

   await SecurityFlags.Catalog.SeedMissingDefaultsAsync(store);
   await SecurityFlags.Ops.RolloutIsAdaptiveMfaEnabledAsync(store, 50d, mutation: FlagMutationContext.By("sec-lead", "Roll out adaptive MFA to 50%"));
   await SecurityFlags.Ops.SetSessionTtlAsync(store, TimeSpan.FromMinutes(15), FlagMutationContext.By("sec-lead", "Tighten session TTL"));
   await SecurityFlags.Ops.KillIsAdaptiveMfaEnabledAsync(store, true, FlagMutationContext.By("oncall-sre", "IdP timeout degradation"));

   Console.WriteLine($"    Current SessionTtl : {flags.SessionTtl()}");
   Console.WriteLine($"    Adaptive MFA eval  : Value={flags.IsAdaptiveMfaEnabled()}, Reason={flags.EvaluateIsAdaptiveMfaEnabled().Reason}");
   Console.WriteLine($"    MQTT retained sent : {sync.TotalPublished} signed updates");

   Console.WriteLine();
   Console.WriteLine("[2] Inspecting Beskar.Audit trail and verifying SHA-256 hash chain...");

   var records = auditSink.Snapshot();

   for (var i = 0; i < records.Count; i++)
   {
      var r = records[i];
      Console.WriteLine($"    #{r.ScopeSequence.Value} [{r.Severity}] {r.EventCode} | actor={r.ActorId} | {r.Message}");
   }

   var prodChain = records
      .Where(static r => r.ScopeType == "flags" && r.ScopeId == "prod")
      .OrderBy(static r => r.ScopeSequence.Value)
      .ToList();

   var chainResult = await AuditChainVerifier.VerifyAsync(ToAsyncEnumerable(prodChain));
   Console.WriteLine();
   Console.WriteLine($"    SHA-256 Hash Chain Valid: {chainResult.IsValid} ({chainResult.VerifiedCount} records verified)");
}
finally
{
   await mqttClient.DisconnectAsync(new DisconnectOptions());
   await mqttClient.DisposeAsync();
   await broker.StopAsync();
   await broker.DisposeAsync();

   SqliteConnection.ClearAllPools();

   if (Directory.Exists(tempDir))
   {
      Directory.Delete(tempDir, recursive: true);
   }
}

static async IAsyncEnumerable<AuditRecord> ToAsyncEnumerable(IReadOnlyList<AuditRecord> items)
{
   for (var i = 0; i < items.Count; i++)
   {
      yield return items[i];
   }

   await Task.CompletedTask;
}
