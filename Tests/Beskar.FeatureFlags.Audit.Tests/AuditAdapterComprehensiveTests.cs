using System.Text.Json;
using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Models;
using Beskar.Audit.DependencyInjection;
using Beskar.Audit.Integrity;
using Beskar.Audit.Sinks.DependencyInjection;
using Beskar.Audit.Sinks.Memory;
using Beskar.FeatureFlags.Audit.DependencyInjection;
using Beskar.FeatureFlags.Audit.Observers;
using Beskar.FeatureFlags.Audit.Options;
using Beskar.FeatureFlags.Audit.Tests.Fixtures;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Audit.Tests;

public sealed class AuditAdapterComprehensiveTests
{
   [Test]
   [Arguments(FlagChangeKind.Created, false, false, "local", "flag.created", AuditSeverity.Notice, "Created flag 'f.k' (v3).")]
   [Arguments(FlagChangeKind.Updated, false, false, "local", "flag.updated", AuditSeverity.Notice, "Updated flag 'f.k' (v3).")]
   [Arguments(FlagChangeKind.Deleted, false, false, "local", "flag.deleted", AuditSeverity.Warning, "Deleted flag 'f.k'.")]
   [Arguments(FlagChangeKind.KillSwitchToggled, true, false, "local", "flag.kill_switch.activated", AuditSeverity.Critical, "ACTIVATED emergency kill switch on flag 'f.k'.")]
   [Arguments(FlagChangeKind.KillSwitchToggled, false, false, "local", "flag.kill_switch.deactivated", AuditSeverity.Warning, "Cleared emergency kill switch on flag 'f.k'.")]
   [Arguments(FlagChangeKind.GlobalKillSwitchToggled, false, true, "local", "flag.global_kill_switch.activated", AuditSeverity.Critical, "ACTIVATED GLOBAL emergency kill switch across all flags.")]
   [Arguments(FlagChangeKind.GlobalKillSwitchToggled, false, false, "local", "flag.global_kill_switch.deactivated", AuditSeverity.Warning, "Cleared GLOBAL emergency kill switch.")]
   [Arguments(FlagChangeKind.Reloaded, false, false, "json-file", "flag.store.reloaded", AuditSeverity.Info, "Reloaded flag snapshot (v3) from 'json-file'.")]
   [Arguments(FlagChangeKind.Reloaded, false, false, null, "flag.store.reloaded", AuditSeverity.Info, "Reloaded flag snapshot (v3) from 'unknown'.")]
   [Arguments((FlagChangeKind)255, false, false, "local", "flag.changed", AuditSeverity.Notice, "Changed flag 'f.k'.")]
   public async Task ClassifiesEveryChangeKindWithExactEventCodeSeverityAndDefaultMessage(
      FlagChangeKind kind,
      bool flagKillActive,
      bool globalKillActive,
      string? source,
      string expectedCode,
      AuditSeverity expectedSeverity,
      string expectedMessage)
   {
      await using var harness = AuditObserverHarness.Create();

      var current = kind is FlagChangeKind.Deleted or FlagChangeKind.GlobalKillSwitchToggled or FlagChangeKind.Reloaded
         ? null
         : FlagDefinition.CreateBoolean("f.k", true, @namespace: "prod").WithKillSwitch(flagKillActive);

      await harness.Observer.OnFlagChangedAsync(new FlagChangeEvent
      {
         FlagKey = "f.k",
         Namespace = "prod",
         Kind = kind,
         Version = 3,
         GlobalKillSwitchActive = globalKillActive,
         Actor = "operator",
         Source = source,
         OccurredAtUtc = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero),
         Current = current
      });

      var records = harness.Sink.Snapshot();
      await Assert.That(records.Count).IsEqualTo(1);

      var record = records[0];
      await Assert.That(record.EventCode).IsEqualTo(expectedCode);
      await Assert.That(record.Severity).IsEqualTo(expectedSeverity);
      await Assert.That(record.Message).IsEqualTo(expectedMessage);
      await Assert.That(record.ScopeType).IsEqualTo("flags");
      await Assert.That(record.ScopeId).IsEqualTo("prod");
      await Assert.That(record.ActorId).IsEqualTo("operator");
      await Assert.That(record.TargetId).IsEqualTo("f.k");
      await Assert.That(record.Category).IsEqualTo("FeatureFlags");
   }

   [Test]
   public async Task KillSwitchToggledWithNullCurrentDefaultsToDeactivatedWarning()
   {
      await using var harness = AuditObserverHarness.Create();

      await harness.Observer.OnFlagChangedAsync(new FlagChangeEvent
      {
         FlagKey = "f.null-current",
         Namespace = "prod",
         Kind = FlagChangeKind.KillSwitchToggled,
         Version = 5,
         Actor = "ops",
         OccurredAtUtc = DateTimeOffset.UtcNow,
         Current = null
      });

      var records = harness.Sink.Snapshot();
      await Assert.That(records.Count).IsEqualTo(1);
      await Assert.That(records[0].EventCode).IsEqualTo("flag.kill_switch.deactivated");
      await Assert.That(records[0].Severity).IsEqualTo(AuditSeverity.Warning);
      await Assert.That(records[0].Message).IsEqualTo("Cleared emergency kill switch on flag 'f.null-current'.");
   }

   [Test]
   [Arguments(false, false, null, true)]
   [Arguments(false, false, "local", true)]
   [Arguments(false, false, "catalog", true)]
   [Arguments(false, false, "file", true)]
   [Arguments(false, false, "efcore:write", true)]
   [Arguments(false, false, "mqtt:node-1", false)]
   [Arguments(false, false, "mqtt:", false)]
   [Arguments(false, false, "MQTT:node-1", true)]
   [Arguments(false, false, "efcore:refresh", false)]
   [Arguments(false, false, "EFCORE:refresh", true)]
   [Arguments(true, false, "mqtt:node-1", true)]
   [Arguments(true, false, "mqtt:remote", true)]
   [Arguments(true, false, "efcore:refresh", false)]
   [Arguments(false, true, "mqtt:node-1", false)]
   [Arguments(false, true, "efcore:refresh", true)]
   [Arguments(true, true, "mqtt:node-1", true)]
   [Arguments(true, true, "efcore:refresh", true)]
   [Arguments(true, true, "local", true)]
   public async Task FiltersRemoteClusterAndInternalRefreshSourcesAccordingToOptions(
      bool auditRemoteCluster,
      bool auditInternalRefreshes,
      string? source,
      bool expectedRecorded)
   {
      var options = new FlagAuditOptions
      {
         AuditRemoteClusterChanges = auditRemoteCluster,
         AuditInternalRefreshes = auditInternalRefreshes
      };

      await using var harness = AuditObserverHarness.Create(options);

      await harness.Observer.OnFlagChangedAsync(new FlagChangeEvent
      {
         FlagKey = "filter.target",
         Namespace = "default",
         Kind = FlagChangeKind.Updated,
         Version = 2,
         Actor = "svc",
         Source = source,
         OccurredAtUtc = DateTimeOffset.UtcNow,
         Current = FlagDefinition.CreateBoolean("filter.target", true)
      });

      var expectedCount = expectedRecorded ? 1 : 0;
      await Assert.That(harness.Sink.Snapshot().Count).IsEqualTo(expectedCount);
   }

   [Test]
   [Arguments(FlagValueKind.None)]
   [Arguments(FlagValueKind.Boolean)]
   [Arguments(FlagValueKind.Int32)]
   [Arguments(FlagValueKind.Int64)]
   [Arguments(FlagValueKind.Double)]
   [Arguments(FlagValueKind.String)]
   [Arguments(FlagValueKind.Decimal)]
   [Arguments(FlagValueKind.TimeSpan)]
   [Arguments(FlagValueKind.DateTimeOffset)]
   [Arguments(FlagValueKind.Json)]
   public async Task RecordsStructuredExtraFieldsFaithfullyAcrossEveryFlagValueKind(FlagValueKind kind)
   {
      await using var harness = AuditObserverHarness.Create();

      var value = CreateSampleValue(kind);
      var key = $"schema.{kind.ToFastString().ToLowerInvariant()}";
      var rule = new FlagRule
      {
         Id = "beta-rule",
         ServeValue = value,
         Conditions = [FlagCondition.Equal("tier", "pro")]
      };

      var current = new FlagDefinition
      {
         Key = key,
         Namespace = "catalog",
         ValueKind = kind,
         Enabled = true,
         KillSwitchActive = false,
         FallthroughValue = value,
         FallthroughRolloutBasisPoints = 4250,
         Rules = [rule],
         Version = 7
      };

      await harness.Observer.OnFlagChangedAsync(new FlagChangeEvent
      {
         FlagKey = key,
         Namespace = "catalog",
         Kind = FlagChangeKind.Created,
         Version = 7,
         GlobalKillSwitchActive = false,
         Actor = "alice",
         Source = "admin-ui",
         Reason = "Launch tier config",
         OccurredAtUtc = new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero),
         Current = current
      });

      var record = harness.Sink.Snapshot().Single();
      using var doc = JsonDocument.Parse(record.PayloadJson);
      var root = doc.RootElement;

      await Assert.That(root.GetProperty("flagKey").GetString()).IsEqualTo(key);
      await Assert.That(root.GetProperty("namespace").GetString()).IsEqualTo("catalog");
      await Assert.That(root.GetProperty("changeKind").GetString()).IsEqualTo("Created");
      await Assert.That(root.GetProperty("version").GetInt64()).IsEqualTo(7L);
      await Assert.That(root.GetProperty("globalKillSwitch").GetBoolean()).IsFalse();
      await Assert.That(root.GetProperty("source").GetString()).IsEqualTo("admin-ui");
      await Assert.That(root.GetProperty("reason").GetString()).IsEqualTo("Launch tier config");
      await Assert.That(root.GetProperty("currentEnabled").GetBoolean()).IsTrue();
      await Assert.That(root.GetProperty("currentKillSwitch").GetBoolean()).IsFalse();
      await Assert.That(root.GetProperty("currentValue").GetString()).IsEqualTo(value.ToInvariantString());
      await Assert.That(root.GetProperty("currentRuleCount").GetInt32()).IsEqualTo(1);
      await Assert.That(root.GetProperty("currentVersion").GetInt64()).IsEqualTo(7L);
      await Assert.That(root.GetProperty("currentRolloutBasisPoints").GetInt32()).IsEqualTo(4250);
      await Assert.That(root.TryGetProperty("previousEnabled", out _)).IsFalse();
      await Assert.That(root.TryGetProperty("previousValue", out _)).IsFalse();
   }

   [Test]
   public async Task RecordsBothPreviousAndCurrentFieldsOnUpdateAndOmitsOptionalFieldsWhenAbsent()
   {
      await using var harness = AuditObserverHarness.Create();

      var previous = FlagDefinition.CreateValue("pricing.limit", FlagValue.FromDecimal(100.50m), @namespace: "billing")
         .WithStamp(4, DateTimeOffset.UtcNow, "old-actor");

      var current = FlagDefinition.CreateValue("pricing.limit", FlagValue.FromDecimal(250.75m), @namespace: "billing")
         .WithStamp(5, DateTimeOffset.UtcNow, "new-actor");

      await harness.Observer.OnFlagChangedAsync(new FlagChangeEvent
      {
         FlagKey = "pricing.limit",
         Namespace = "billing",
         Kind = FlagChangeKind.Updated,
         Version = 5,
         GlobalKillSwitchActive = true,
         Actor = "finance-bot",
         Source = null,
         Reason = null,
         OccurredAtUtc = DateTimeOffset.UtcNow,
         Previous = previous,
         Current = current
      });

      var record = harness.Sink.Snapshot().Single();
      using var doc = JsonDocument.Parse(record.PayloadJson);
      var root = doc.RootElement;

      await Assert.That(root.GetProperty("globalKillSwitch").GetBoolean()).IsTrue();
      await Assert.That(root.GetProperty("previousEnabled").GetBoolean()).IsTrue();
      await Assert.That(root.GetProperty("previousKillSwitch").GetBoolean()).IsFalse();
      await Assert.That(root.GetProperty("previousValue").GetString()).IsEqualTo("100.50");
      await Assert.That(root.GetProperty("previousVersion").GetInt64()).IsEqualTo(4L);
      await Assert.That(root.GetProperty("currentValue").GetString()).IsEqualTo("250.75");
      await Assert.That(root.GetProperty("currentVersion").GetInt64()).IsEqualTo(5L);
      await Assert.That(root.GetProperty("currentRuleCount").GetInt32()).IsEqualTo(0);
      await Assert.That(root.TryGetProperty("source", out _)).IsFalse();
      await Assert.That(root.TryGetProperty("reason", out _)).IsFalse();
      await Assert.That(root.TryGetProperty("currentRolloutBasisPoints", out _)).IsFalse();
   }

   [Test]
   public async Task DeletedEventIncludesPreviousSnapshotAndOmitsCurrentSnapshotFields()
   {
      await using var harness = AuditObserverHarness.Create();

      var previous = FlagDefinition.CreateBoolean("legacy.toggle", true, @namespace: "legacy")
         .WithStamp(9, DateTimeOffset.UtcNow, "admin");

      await harness.Observer.OnFlagChangedAsync(new FlagChangeEvent
      {
         FlagKey = "legacy.toggle",
         Namespace = "legacy",
         Kind = FlagChangeKind.Deleted,
         Version = 10,
         Actor = "cleanup-job",
         Reason = "Sunset completed",
         OccurredAtUtc = DateTimeOffset.UtcNow,
         Previous = previous,
         Current = null
      });

      var record = harness.Sink.Snapshot().Single();
      using var doc = JsonDocument.Parse(record.PayloadJson);
      var root = doc.RootElement;

      await Assert.That(root.GetProperty("previousEnabled").GetBoolean()).IsTrue();
      await Assert.That(root.GetProperty("previousVersion").GetInt64()).IsEqualTo(9L);
      await Assert.That(root.TryGetProperty("currentEnabled", out _)).IsFalse();
      await Assert.That(root.TryGetProperty("currentValue", out _)).IsFalse();
      await Assert.That(root.TryGetProperty("currentRuleCount", out _)).IsFalse();
   }

   [Test]
   [Arguments(AuditSeverity.Info, AuditSeverity.Warning)]
   [Arguments(AuditSeverity.Notice, AuditSeverity.Critical)]
   [Arguments(AuditSeverity.Warning, AuditSeverity.Security)]
   [Arguments(AuditSeverity.Security, AuditSeverity.Critical)]
   public async Task CustomDefaultAndKillSwitchSeveritiesApplyOnlyToConfigurableKinds(
      AuditSeverity defaultSeverity,
      AuditSeverity killSeverity)
   {
      var options = new FlagAuditOptions
      {
         DefaultSeverity = defaultSeverity,
         KillSwitchSeverity = killSeverity
      };

      await using var harness = AuditObserverHarness.Create(options);

      var activeFlag = FlagDefinition.CreateBoolean("sev.flag", true);
      var killedFlag = activeFlag.WithKillSwitch(true);

      await harness.Observer.OnFlagChangedAsync(MakeEvent("sev.flag", FlagChangeKind.Created, current: activeFlag));
      await harness.Observer.OnFlagChangedAsync(MakeEvent("sev.flag", FlagChangeKind.Updated, previous: activeFlag, current: activeFlag));
      await harness.Observer.OnFlagChangedAsync(MakeEvent("sev.flag", FlagChangeKind.KillSwitchToggled, previous: activeFlag, current: killedFlag));
      await harness.Observer.OnFlagChangedAsync(MakeEvent("sev.flag", FlagChangeKind.KillSwitchToggled, previous: killedFlag, current: activeFlag));
      await harness.Observer.OnFlagChangedAsync(MakeEvent("*", FlagChangeKind.GlobalKillSwitchToggled, globalKillActive: true));
      await harness.Observer.OnFlagChangedAsync(MakeEvent("*", FlagChangeKind.GlobalKillSwitchToggled, globalKillActive: false));
      await harness.Observer.OnFlagChangedAsync(MakeEvent("sev.flag", FlagChangeKind.Deleted, previous: activeFlag));
      await harness.Observer.OnFlagChangedAsync(MakeEvent("*", FlagChangeKind.Reloaded));
      await harness.Observer.OnFlagChangedAsync(MakeEvent("sev.flag", (FlagChangeKind)99));

      var records = harness.Sink.Snapshot();
      await Assert.That(records.Count).IsEqualTo(9);
      await Assert.That(records[0].Severity).IsEqualTo(defaultSeverity);
      await Assert.That(records[1].Severity).IsEqualTo(defaultSeverity);
      await Assert.That(records[2].Severity).IsEqualTo(killSeverity);
      await Assert.That(records[3].Severity).IsEqualTo(AuditSeverity.Warning);
      await Assert.That(records[4].Severity).IsEqualTo(killSeverity);
      await Assert.That(records[5].Severity).IsEqualTo(AuditSeverity.Warning);
      await Assert.That(records[6].Severity).IsEqualTo(AuditSeverity.Warning);
      await Assert.That(records[7].Severity).IsEqualTo(AuditSeverity.Info);
      await Assert.That(records[8].Severity).IsEqualTo(defaultSeverity);
   }

   [Test]
   [Arguments("Compliance", "feature-flags", "alice", "alice")]
   [Arguments("ReleaseOps", "tenant-flags", null, "system")]
   [Arguments("Security", "global-flags", "ci-bot", "ci-bot")]
   public async Task CustomCategoryScopeTypeAndActorFallbackArePropagatedAccurately(
      string category,
      string scopeType,
      string? actor,
      string expectedActor)
   {
      var options = new FlagAuditOptions
      {
         Category = category,
         ScopeType = scopeType
      };

      await using var harness = AuditObserverHarness.Create(options);

      await harness.Observer.OnFlagChangedAsync(new FlagChangeEvent
      {
         FlagKey = "meta.flag",
         Namespace = "eu-west",
         Kind = FlagChangeKind.Created,
         Version = 1,
         Actor = actor,
         OccurredAtUtc = DateTimeOffset.UtcNow,
         Current = FlagDefinition.CreateBoolean("meta.flag", true, @namespace: "eu-west")
      });

      var record = harness.Sink.Snapshot().Single();
      await Assert.That(record.Category).IsEqualTo(category);
      await Assert.That(record.ScopeType).IsEqualTo(scopeType);
      await Assert.That(record.ScopeId).IsEqualTo("eu-west");
      await Assert.That(record.ActorId).IsEqualTo(expectedActor);
   }

   [Test]
   [Arguments(FlagChangeKind.Created, "CUSTOM-CREATED", "CUSTOM-CREATED")]
   [Arguments(FlagChangeKind.Created, null, "Created flag 'fmt.flag' (v2).")]
   [Arguments(FlagChangeKind.Updated, "CUSTOM-UPDATED", "CUSTOM-UPDATED")]
   [Arguments(FlagChangeKind.Updated, null, "Updated flag 'fmt.flag' (v2).")]
   [Arguments(FlagChangeKind.Deleted, "CUSTOM-DELETED", "CUSTOM-DELETED")]
   [Arguments(FlagChangeKind.Deleted, null, "Deleted flag 'fmt.flag'.")]
   public async Task MessageFormatterFallsBackToDefaultMessageOnlyWhenReturningNull(
      FlagChangeKind kind,
      string? formattedMessage,
      string expectedMessage)
   {
      var options = new FlagAuditOptions
      {
         MessageFormatter = _ => formattedMessage
      };

      await using var harness = AuditObserverHarness.Create(options);

      await harness.Observer.OnFlagChangedAsync(new FlagChangeEvent
      {
         FlagKey = "fmt.flag",
         Namespace = "prod",
         Kind = kind,
         Version = 2,
         Actor = "tester",
         OccurredAtUtc = DateTimeOffset.UtcNow,
         Current = kind == FlagChangeKind.Deleted ? null : FlagDefinition.CreateBoolean("fmt.flag", true, @namespace: "prod")
      });

      var record = harness.Sink.Snapshot().Single();
      await Assert.That(record.Message).IsEqualTo(expectedMessage);
   }

   [Test]
   public async Task MultiNamespaceMutationsMaintainIndependentValidCryptographicHashChains()
   {
      var services = new ServiceCollection();

      services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder)
         .AddInMemorySink();

      services.AddBeskarFeatureFlags()
         .UseBeskarAudit();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();

      string[] namespaces = ["billing", "auth", "payments"];

      for (var round = 0; round < 4; round++)
      {
         for (var n = 0; n < namespaces.Length; n++)
         {
            var ns = namespaces[n];
            var key = $"{ns}.feature-{round % 2}";
            await store.SetAsync(
               FlagDefinition.CreateValue(key, FlagValue.FromInt32(round * 10 + n), @namespace: ns),
               FlagMutationContext.By($"actor-{round}", $"round-{round}"));
         }
      }

      await store.SetKillSwitchAsync("billing.feature-0", true, FlagValue.FromInt32(0), FlagMutationContext.By("sre", "billing incident"));
      await store.SetGlobalKillSwitchAsync(true, FlagMutationContext.By("ic", "global freeze"));
      await store.SetGlobalKillSwitchAsync(false, FlagMutationContext.By("ic", "global thaw"));
      await store.RemoveAsync("payments.feature-1", FlagMutationContext.By("cleanup", "retired"));

      var records = sink.Snapshot();
      await Assert.That(records.Count).IsEqualTo(16);

      string[] allScopes = ["billing", "auth", "payments", "*"];
      int[] expectedCounts = [5, 4, 5, 2];

      for (var i = 0; i < allScopes.Length; i++)
      {
         var scopeId = allScopes[i];
         var scoped = records
            .Where(r => r.ScopeType == "flags" && r.ScopeId == scopeId)
            .OrderBy(static r => r.ScopeSequence.Value)
            .ToList();

         await Assert.That(scoped.Count).IsEqualTo(expectedCounts[i]);

         var verification = await AuditChainVerifier.VerifyAsync(ToAsyncEnumerable(scoped));
         await Assert.That(verification.IsValid).IsTrue();
         await Assert.That(verification.VerifiedCount).IsEqualTo(expectedCounts[i]);
      }
   }

   [Test]
   public async Task GeneratedFlagSetsFullLifecycleAuditsRolloutsConfigChangesAndKillSwitchesEndToEnd()
   {
      var services = new ServiceCollection();

      services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder)
         .AddInMemorySink();

      services.AddBeskarFeatureFlags()
         .AddFlagSet<AuditedFlags>()
         .AddFlagSet<ReleaseSafetyFlags>()
         .UseBeskarAudit();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();

      await AuditedFlags.Catalog.SeedMissingDefaultsAsync(store);
      await ReleaseSafetyFlags.Catalog.SeedMissingDefaultsAsync(store);

      await ReleaseSafetyFlags.Ops.RolloutIsExpressCheckoutEnabledAsync(store, 25.5d, mutation: FlagMutationContext.By("pm", "Canary"));
      await ReleaseSafetyFlags.Ops.SetSamplingRatioAsync(store, 0.75d, FlagMutationContext.By("sre", "Increase traces"));
      await ReleaseSafetyFlags.Ops.KillIsExpressCheckoutEnabledAsync(store, true, FlagMutationContext.By("sre", "Rollback"));
      await ReleaseSafetyFlags.Ops.KillIsExpressCheckoutEnabledAsync(store, false, FlagMutationContext.By("sre", "Recovered"));

      var records = sink.Snapshot();
      await Assert.That(records.Count).IsEqualTo(7);

      var prodRecords = records
         .Where(static r => r.ScopeId == "prod")
         .OrderBy(static r => r.ScopeSequence.Value)
         .ToList();

      await Assert.That(prodRecords.Count).IsEqualTo(6);

      var canaryRecord = prodRecords[2];
      using (var doc = JsonDocument.Parse(canaryRecord.PayloadJson))
      {
         await Assert.That(doc.RootElement.GetProperty("currentRolloutBasisPoints").GetInt32()).IsEqualTo(2550);
         await Assert.That(doc.RootElement.GetProperty("reason").GetString()).IsEqualTo("Canary");
      }

      var samplingRecord = prodRecords[3];
      using (var doc = JsonDocument.Parse(samplingRecord.PayloadJson))
      {
         await Assert.That(doc.RootElement.GetProperty("previousValue").GetString()).IsEqualTo("0.5");
         await Assert.That(doc.RootElement.GetProperty("currentValue").GetString()).IsEqualTo("0.75");
      }

      var verification = await AuditChainVerifier.VerifyAsync(ToAsyncEnumerable(prodRecords));
      await Assert.That(verification.IsValid).IsTrue();
      await Assert.That(verification.VerifiedCount).IsEqualTo(6);
   }

   [Test]
   public async Task UseBeskarAuditGuardsNullBuilderAndRegistersOptionsSingleton()
   {
      IFlagBuilder nullBuilder = null!;
      await Assert.That(() => nullBuilder.UseBeskarAudit()).Throws<ArgumentNullException>();

      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();
      services.AddBeskarFeatureFlags()
         .UseBeskarAudit(o =>
         {
            o.Category = "PlatformFlags";
            o.AuditRemoteClusterChanges = true;
         });

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var options = provider.GetRequiredService<FlagAuditOptions>();
      var observers = provider.GetServices<IFlagChangeObserver>().ToList();

      await Assert.That(options.Category).IsEqualTo("PlatformFlags");
      await Assert.That(options.AuditRemoteClusterChanges).IsTrue();
      await Assert.That(options.AuditInternalRefreshes).IsFalse();
      await Assert.That(observers.OfType<AuditingFlagChangeObserver>().Count()).IsEqualTo(1);
   }

   [Test]
   public async Task ConcurrentStoreMutationsProduceCompleteValidAuditTrailWithoutDrops()
   {
      var services = new ServiceCollection();

      services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder)
         .AddInMemorySink();

      services.AddBeskarFeatureFlags()
         .UseBeskarAudit();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();

      var tasks = new Task[20];

      for (var i = 0; i < tasks.Length; i++)
      {
         var idx = i;
         tasks[i] = store.SetAsync(
            FlagDefinition.CreateValue($"concurrent.flag.{idx}", FlagValue.FromInt32(idx), @namespace: "load"),
            FlagMutationContext.By($"worker-{idx}", "concurrent write")).AsTask();
      }

      await Task.WhenAll(tasks);

      var records = sink.Snapshot();
      await Assert.That(records.Count).IsEqualTo(20);

      var ordered = records.OrderBy(static r => r.ScopeSequence.Value).ToList();
      var verification = await AuditChainVerifier.VerifyAsync(ToAsyncEnumerable(ordered));
      await Assert.That(verification.IsValid).IsTrue();
      await Assert.That(verification.VerifiedCount).IsEqualTo(20);
   }

   private static FlagChangeEvent MakeEvent(
      string key,
      FlagChangeKind kind,
      FlagDefinition? previous = null,
      FlagDefinition? current = null,
      bool globalKillActive = false)
      => new()
      {
         FlagKey = key,
         Namespace = "default",
         Kind = kind,
         Version = 1,
         GlobalKillSwitchActive = globalKillActive,
         Actor = "tester",
         OccurredAtUtc = DateTimeOffset.UtcNow,
         Previous = previous,
         Current = current
      };

   private static FlagValue CreateSampleValue(FlagValueKind kind)
      => kind switch
      {
         FlagValueKind.Boolean => FlagValue.True,
         FlagValueKind.Int32 => FlagValue.FromInt32(-12345),
         FlagValueKind.Int64 => FlagValue.FromInt64(9_000_000_000_001L),
         FlagValueKind.Double => FlagValue.FromDouble(2.718281828459d),
         FlagValueKind.String => FlagValue.FromString("audit-value-日本語"),
         FlagValueKind.Decimal => FlagValue.FromDecimal(9999.95m),
         FlagValueKind.TimeSpan => FlagValue.FromTimeSpan(TimeSpan.FromSeconds(90.5d)),
         FlagValueKind.DateTimeOffset => FlagValue.FromDateTimeOffset(new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero)),
         FlagValueKind.Json => FlagValue.FromJson("{\"region\":\"eu\",\"max\":5}"),
         _ => FlagValue.None
      };

   private static async IAsyncEnumerable<AuditRecord> ToAsyncEnumerable(IReadOnlyList<AuditRecord> items)
   {
      for (var i = 0; i < items.Count; i++)
      {
         yield return items[i];
      }

      await Task.CompletedTask;
   }
}
