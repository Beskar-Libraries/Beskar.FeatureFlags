using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Models;
using Beskar.Audit.DependencyInjection;
using Beskar.Audit.Integrity;
using Beskar.Audit.Sinks.DependencyInjection;
using Beskar.Audit.Sinks.Memory;
using Beskar.FeatureFlags.Audit.DependencyInjection;
using Beskar.FeatureFlags.Audit.Tests.Fixtures;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Audit.Tests;

public sealed class AuditAdapterTests
{
   [Test]
   public async Task RecordsMutationsKillSwitchesCustomMessagesAndValidHashChain()
   {
      var services = new ServiceCollection();

      services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder)
         .AddInMemorySink();

      services.AddBeskarFeatureFlags()
         .AddFlagSet<AuditedFlags>()
         .UseBeskarAudit(o =>
         {
            o.MessageFormatter = change => change.Kind == FlagChangeKind.KillSwitchToggled
               ? $"CUSTOM-KILL:{change.FlagKey}:{change.Actor}"
               : null;
         });

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();

      await AuditedFlags.Catalog.SeedMissingDefaultsAsync(store);
      await AuditedFlags.Ops.SetIsMfaRequiredAsync(store, true, FlagMutationContext.By("marvin", "Enable MFA"));
      await AuditedFlags.Ops.KillIsMfaRequiredAsync(store, true, FlagMutationContext.By("oncall", "Lockout bug"));
      await AuditedFlags.Ops.KillIsMfaRequiredAsync(store, false, FlagMutationContext.By("oncall", "Resolved"));
      await store.SetGlobalKillSwitchAsync(true, FlagMutationContext.By("ic", "Freeze"));
      await store.SetGlobalKillSwitchAsync(false, FlagMutationContext.By("ic", "Unfreeze"));
      await store.RemoveAsync(AuditedFlags.Keys.IsMfaRequired, FlagMutationContext.By("cleanup"));

      var records = sink.Snapshot();

      await Assert.That(records.Count).IsEqualTo(7);

      var killOn = records.Single(static r => r.EventCode == "flag.kill_switch.activated");
      await Assert.That(killOn.Severity).IsEqualTo(AuditSeverity.Critical);
      await Assert.That(killOn.Message).IsEqualTo("CUSTOM-KILL:audit.mfa-required:oncall");

      var created = records.Single(static r => r.EventCode == "flag.created");
      await Assert.That(created.Message).Contains("Created flag 'audit.mfa-required'");

      var deleted = records.Single(static r => r.EventCode == "flag.deleted");
      await Assert.That(deleted.Severity).IsEqualTo(AuditSeverity.Warning);

      var secChain = records
         .Where(static r => r.ScopeType == "flags" && r.ScopeId == "sec")
         .OrderBy(static r => r.ScopeSequence.Value)
         .ToList();

      var verified = await AuditChainVerifier.VerifyAsync(ToAsyncEnumerable(secChain));
      await Assert.That(verified.IsValid).IsTrue();
      await Assert.That(verified.VerifiedCount).IsEqualTo(secChain.Count);
   }

   [Test]
   public async Task SkipsRemoteMqttAndInternalRefreshEventsUnlessEnabled()
   {
      var services = new ServiceCollection();

      services.AddBeskarAudit()
         .AddInMemorySink();

      services.AddBeskarFeatureFlags()
         .UseBeskarAudit();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();

      await store.SetAsync(FlagDefinition.CreateBoolean("f.remote", true), FlagMutationContext.By("peer", "sync", "mqtt:node-2"));
      await store.ReplaceAllAsync([FlagDefinition.CreateBoolean("f.remote", true)], mutation: FlagMutationContext.By("ef", "refresh", "efcore:refresh"));

      await Assert.That(sink.Snapshot().Count).IsEqualTo(0);

      await store.SetAsync(FlagDefinition.CreateBoolean("f.local", true), FlagMutationContext.By("alice", "local"));

      await Assert.That(sink.Snapshot().Count).IsEqualTo(1);
   }

   private static async IAsyncEnumerable<AuditRecord> ToAsyncEnumerable(IReadOnlyList<AuditRecord> items)
   {
      for (var i = 0; i < items.Count; i++)
      {
         yield return items[i];
      }

      await Task.CompletedTask;
   }
}
