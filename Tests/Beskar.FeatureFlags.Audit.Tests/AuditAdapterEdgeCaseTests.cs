using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.DependencyInjection;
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

public sealed class AuditAdapterEdgeCaseTests
{
   [Test]
   public async Task RecordsStructuredExtraFieldsCustomSeveritiesAndReloadEvents()
   {
      var services = new ServiceCollection();

      services.AddBeskarAudit()
         .AddInMemorySink();

      services.AddBeskarFeatureFlags()
         .UseBeskarAudit(o =>
         {
            o.Category = "CustomFlagsCat";
            o.ScopeType = "ff-scope";
            o.DefaultSeverity = AuditSeverity.Info;
            o.KillSwitchSeverity = AuditSeverity.Security;
            o.AuditRemoteClusterChanges = true;
            o.AuditInternalRefreshes = true;
         });

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();

      await store.SetAsync(
         FlagDefinition.CreateBoolean("billing.v3", true, @namespace: "eu"),
         FlagMutationContext.By("marvin", "Initial launch", "mqtt:node-2"));

      await store.SetPercentageRolloutAsync(
         "billing.v3",
         35d,
         mutation: FlagMutationContext.By("marvin", "Canary 35%"));

      await store.SetKillSwitchAsync(
         "billing.v3",
         true,
         FlagValue.False,
         FlagMutationContext.By("sre", "Outage"));

      await store.ReplaceAllAsync(
         [FlagDefinition.CreateBoolean("billing.v3", false, @namespace: "eu")],
         globalKillSwitchActive: false,
         mutation: FlagMutationContext.By("efcore", "DB sync", "efcore:refresh"));

      var records = sink.Snapshot();

      await Assert.That(records.Count).IsEqualTo(4);

      var created = records[0];
      await Assert.That(created.Category).IsEqualTo("CustomFlagsCat");
      await Assert.That(created.ScopeType).IsEqualTo("ff-scope");
      await Assert.That(created.ScopeId).IsEqualTo("eu");
      await Assert.That(created.Severity).IsEqualTo(AuditSeverity.Info);
      await Assert.That(created.PayloadJson).Contains("\"source\":\"mqtt:node-2\"");
      await Assert.That(created.PayloadJson).Contains("\"reason\":\"Initial launch\"");

      var rollout = records[1];
      await Assert.That(rollout.PayloadJson).Contains("\"currentRolloutBasisPoints\":3500");
      await Assert.That(rollout.PayloadJson).Contains("\"previousEnabled\":true");

      var kill = records[2];
      await Assert.That(kill.Severity).IsEqualTo(AuditSeverity.Security);
      await Assert.That(kill.PayloadJson).Contains("\"currentKillSwitch\":true");

      var reload = records[3];
      await Assert.That(reload.EventCode).IsEqualTo("flag.store.reloaded");
      await Assert.That(reload.Severity).IsEqualTo(AuditSeverity.Info);
   }

   [Test]
   public async Task MessageFormatterOverridesAllChangeKindsWhenNonNull()
   {
      var services = new ServiceCollection();

      services.AddBeskarAudit()
         .AddInMemorySink();

      services.AddBeskarFeatureFlags()
         .UseBeskarAudit(o => o.MessageFormatter = change => $"[{change.Kind.ToFastString()}] {change.FlagKey}");

      await using var provider = services.BuildServiceProvider();

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();

      await store.SetAsync(FlagDefinition.CreateBoolean("a.b", false));
      await store.SetAsync(FlagDefinition.CreateBoolean("a.b", true));
      await store.SetGlobalKillSwitchAsync(true);
      await store.RemoveAsync("a.b");

      var records = sink.Snapshot();

      await Assert.That(records.Count).IsEqualTo(4);
      await Assert.That(records[0].Message).IsEqualTo("[Created] a.b");
      await Assert.That(records[1].Message).IsEqualTo("[Updated] a.b");
      await Assert.That(records[2].Message).IsEqualTo("[GlobalKillSwitchToggled] *");
      await Assert.That(records[3].Message).IsEqualTo("[Deleted] a.b");
   }

   [Test]
   public async Task KillingEnabledByDefaultFeatureFlagDisablesFeatureAndRecordsAudit()
   {
      var services = new ServiceCollection();

      services.AddBeskarAudit()
         .AddInMemorySink();

      services.AddBeskarFeatureFlags()
         .AddFlagSet<ReleaseSafetyFlags>()
         .UseBeskarAudit();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var flags = provider.GetRequiredService<ReleaseSafetyFlags>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();

      await ReleaseSafetyFlags.Catalog.SeedMissingDefaultsAsync(store);
      await Assert.That(flags.IsExpressCheckoutEnabled()).IsTrue();

      await ReleaseSafetyFlags.Ops.KillIsExpressCheckoutEnabledAsync(store, active: true, FlagMutationContext.By("oncall", "Payment errors"));

      var eval = flags.EvaluateIsExpressCheckoutEnabled();
      await Assert.That(eval.Reason).IsEqualTo(FlagEvaluationReason.KillSwitch);
      await Assert.That(eval.Value).IsFalse();
      await Assert.That(sink.Snapshot().Any(static r => r.EventCode == "flag.kill_switch.activated")).IsTrue();
   }

   [Test]
   public async Task LiveConfigNumericBoundsClampNonFiniteValuesSafely()
   {
      var services = new ServiceCollection();

      services.AddBeskarFeatureFlags()
         .AddFlagSet<ReleaseSafetyFlags>();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var flags = provider.GetRequiredService<ReleaseSafetyFlags>();

      await ReleaseSafetyFlags.Catalog.SeedMissingDefaultsAsync(store);
      await ReleaseSafetyFlags.Ops.SetSamplingRatioAsync(store, double.NaN);

      var ratio = flags.SamplingRatio();

      await Assert.That(double.IsFinite(ratio)).IsTrue();
      await Assert.That(ratio).IsGreaterThanOrEqualTo(0.0d);
      await Assert.That(ratio).IsLessThanOrEqualTo(1.0d);
   }
}
