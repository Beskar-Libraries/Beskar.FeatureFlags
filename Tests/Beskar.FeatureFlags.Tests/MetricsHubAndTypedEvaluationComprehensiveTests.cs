using System.Diagnostics.Metrics;
using System.Globalization;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Beskar.FeatureFlags.Tests.Fixtures;

namespace Beskar.FeatureFlags.Tests;

public sealed class MetricsHubAndTypedEvaluationComprehensiveTests
{
   [Test]
   [Arguments(FlagEvaluationReason.StaticDefault, 0, 0, 0, 0)]
   [Arguments(FlagEvaluationReason.RuleMatch, 1, 0, 0, 0)]
   [Arguments(FlagEvaluationReason.PercentageRollout, 0, 1, 0, 0)]
   [Arguments(FlagEvaluationReason.Fallthrough, 0, 0, 0, 0)]
   [Arguments(FlagEvaluationReason.Disabled, 0, 0, 0, 0)]
   [Arguments(FlagEvaluationReason.KillSwitch, 0, 0, 1, 0)]
   [Arguments(FlagEvaluationReason.GlobalKillSwitch, 0, 0, 1, 0)]
   [Arguments(FlagEvaluationReason.PrerequisiteFailed, 0, 0, 0, 0)]
   [Arguments(FlagEvaluationReason.ScheduleInactive, 0, 0, 0, 0)]
   [Arguments(FlagEvaluationReason.FlagNotFound, 0, 0, 0, 1)]
   [Arguments(FlagEvaluationReason.TypeMismatch, 0, 0, 0, 0)]
   [Arguments(FlagEvaluationReason.Error, 0, 0, 0, 0)]
   public async Task FlagMetricsRecordsAtomicCountersAndMeterInstrumentsForEveryReason(
      FlagEvaluationReason reason,
      long expectedRules,
      long expectedRollouts,
      long expectedKills,
      long expectedMissing)
   {
      using var metrics = new FlagMetrics();
      long meterEvaluations = 0;
      long meterKillHits = 0;
      long meterMutations = 0;

      using var listener = new MeterListener();
      listener.InstrumentPublished = (instrument, meterListener) =>
      {
         if (ReferenceEquals(instrument.Meter, metrics.Meter))
         {
            meterListener.EnableMeasurementEvents(instrument);
         }
      };
      listener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
      {
         switch (instrument.Name)
         {
            case "beskar.feature_flags.evaluations":
               Interlocked.Add(ref meterEvaluations, measurement);
               break;

            case "beskar.feature_flags.kill_switch_hits":
               Interlocked.Add(ref meterKillHits, measurement);
               break;

            case "beskar.feature_flags.mutations":
               Interlocked.Add(ref meterMutations, measurement);
               break;
         }
      });
      listener.Start();

      metrics.RecordEvaluation(reason);
      metrics.RecordMutation();

      var snap = metrics.CaptureSnapshot();

      await Assert.That(snap.TotalEvaluations).IsEqualTo(1L);
      await Assert.That(snap.RuleMatches).IsEqualTo(expectedRules);
      await Assert.That(snap.RolloutEvaluations).IsEqualTo(expectedRollouts);
      await Assert.That(snap.KillSwitchHits).IsEqualTo(expectedKills);
      await Assert.That(snap.MissingFlags).IsEqualTo(expectedMissing);
      await Assert.That(snap.Mutations).IsEqualTo(1L);
      await Assert.That(Volatile.Read(ref meterEvaluations)).IsEqualTo(1L);
      await Assert.That(Volatile.Read(ref meterKillHits)).IsEqualTo(expectedKills);
      await Assert.That(Volatile.Read(ref meterMutations)).IsEqualTo(1L);
   }

   [Test]
   public async Task FlagMetricsCountersStayExactUnderHighConcurrency()
   {
      using var metrics = new FlagMetrics();
      const int workers = 8;
      const int iterations = 250;

      var tasks = new Task[workers];

      for (var w = 0; w < workers; w++)
      {
         tasks[w] = Task.Run(() =>
         {
            for (var i = 0; i < iterations; i++)
            {
               metrics.RecordEvaluation(FlagEvaluationReason.RuleMatch);
               metrics.RecordEvaluation(FlagEvaluationReason.PercentageRollout);
               metrics.RecordEvaluation(FlagEvaluationReason.KillSwitch);
               metrics.RecordEvaluation(FlagEvaluationReason.GlobalKillSwitch);
               metrics.RecordEvaluation(FlagEvaluationReason.FlagNotFound);
               metrics.RecordEvaluation(FlagEvaluationReason.Fallthrough);
               metrics.RecordMutation();
            }
         });
      }

      await Task.WhenAll(tasks);

      var snap = metrics.CaptureSnapshot();
      var perKind = (long)(workers * iterations);

      await Assert.That(snap.TotalEvaluations).IsEqualTo(perKind * 6L);
      await Assert.That(snap.RuleMatches).IsEqualTo(perKind);
      await Assert.That(snap.RolloutEvaluations).IsEqualTo(perKind);
      await Assert.That(snap.KillSwitchHits).IsEqualTo(perKind * 2L);
      await Assert.That(snap.MissingFlags).IsEqualTo(perKind);
      await Assert.That(snap.Mutations).IsEqualTo(perKind);
   }

   [Test]
   [Arguments(null, "alpha", true)]
   [Arguments(null, "beta", true)]
   [Arguments("alpha", "alpha", true)]
   [Arguments("alpha", "beta", false)]
   [Arguments("alpha", "*", true)]
   [Arguments("*", "*", true)]
   [Arguments("ALPHA", "alpha", false)]
   public async Task FlagChangeHubFiltersKeysAndWildcardsDeterministically(
      string? filter,
      string emittedKey,
      bool shouldReceive)
   {
      var hub = new FlagChangeHub();
      var received = new List<FlagChangeEvent>();
      using var cts = new CancellationTokenSource();

      var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var consumer = Task.Run(async () =>
      {
         var enumerator = hub.WatchAsync(filter, cts.Token).GetAsyncEnumerator(cts.Token);

         try
         {
            var moveTask = enumerator.MoveNextAsync().AsTask();
            ready.TrySetResult();

            while (await moveTask)
            {
               received.Add(enumerator.Current);

               if (string.Equals(enumerator.Current.FlagKey, "*", StringComparison.Ordinal)
                  && enumerator.Current.Reason == "sentinel")
               {
                  break;
               }

               moveTask = enumerator.MoveNextAsync().AsTask();
            }
         }
         catch (OperationCanceledException)
         {
         }
         finally
         {
            await enumerator.DisposeAsync();
         }
      });

      await ready.Task;

      await hub.OnFlagChangedAsync(MakeEvent(emittedKey, "target"));
      await hub.OnFlagChangedAsync(MakeEvent("*", "sentinel"));

      await consumer.WaitAsync(TimeSpan.FromSeconds(5));

      var matchedTarget = received.Any(static e => e.Reason == "target");
      await Assert.That(matchedTarget).IsEqualTo(shouldReceive);
      await Assert.That(hub.SubscriberCount).IsEqualTo(0);
   }

   [Test]
   public async Task FlagChangeHubBroadcastsToMultipleSubscribersAndCleansUpCancelledConsumers()
   {
      var hub = new FlagChangeHub();
      var sub1Events = new List<string>();
      var sub2Events = new List<string>();

      using var cts1 = new CancellationTokenSource();
      using var cts2 = new CancellationTokenSource();

      var sub1GotFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var sub2GotSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var task1 = Task.Run(async () =>
      {
         try
         {
            await foreach (var evt in hub.WatchAsync(null, cts1.Token))
            {
               sub1Events.Add(evt.FlagKey);

               if (evt.FlagKey == "evt.1")
               {
                  sub1GotFirst.TrySetResult();
               }
            }
         }
         catch (OperationCanceledException)
         {
         }
      });

      var task2 = Task.Run(async () =>
      {
         try
         {
            await foreach (var evt in hub.WatchAsync(null, cts2.Token))
            {
               sub2Events.Add(evt.FlagKey);

               if (evt.FlagKey == "evt.2")
               {
                  sub2GotSecond.TrySetResult();
               }
            }
         }
         catch (OperationCanceledException)
         {
         }
      });

      while (hub.SubscriberCount < 2)
      {
         await Task.Yield();
      }

      await hub.OnFlagChangedAsync(MakeEvent("evt.1", "first"));
      await sub1GotFirst.Task.WaitAsync(TimeSpan.FromSeconds(5));

      cts1.Cancel();
      await task1.WaitAsync(TimeSpan.FromSeconds(5));
      await Assert.That(hub.SubscriberCount).IsEqualTo(1);

      await hub.OnFlagChangedAsync(MakeEvent("evt.2", "second"));
      await sub2GotSecond.Task.WaitAsync(TimeSpan.FromSeconds(5));

      cts2.Cancel();
      await task2.WaitAsync(TimeSpan.FromSeconds(5));

      await Assert.That(hub.SubscriberCount).IsEqualTo(0);
      await Assert.That(sub1Events).Contains("evt.1");
      await Assert.That(sub2Events).Contains("evt.1");
      await Assert.That(sub2Events).Contains("evt.2");
   }

   [Test]
   [Arguments(FlagValueKind.Boolean)]
   [Arguments(FlagValueKind.Int32)]
   [Arguments(FlagValueKind.Int64)]
   [Arguments(FlagValueKind.Double)]
   [Arguments(FlagValueKind.Decimal)]
   [Arguments(FlagValueKind.String)]
   [Arguments(FlagValueKind.TimeSpan)]
   [Arguments(FlagValueKind.DateTimeOffset)]
   [Arguments(FlagValueKind.Json)]
   public async Task EvaluatorFastPathAndSlowPathReturnIdenticalResultsForEveryTypedMethod(FlagValueKind kind)
   {
      var store = new InMemoryFlagStore();
      var value = CreateSampleValue(kind);

      var fastDef = FlagDefinition.CreateValue("typed.fast", value);
      var slowDef = new FlagDefinition
      {
         Key = "typed.slow",
         ValueKind = kind,
         Enabled = true,
         FallthroughValue = value,
         FallthroughVariantKey = "v-slow",
         Rules =
         [
            new FlagRule
            {
               Id = "never-matches",
               ServeValue = value,
               Conditions = [FlagCondition.Equal("never", "match")]
            }
         ]
      };

      await store.SetAsync(fastDef);
      await store.SetAsync(slowDef);

      await Assert.That(fastDef.IsFastFallthrough).IsTrue();
      await Assert.That(slowDef.IsFastFallthrough).IsFalse();

      using var metrics = new FlagMetrics();
      var evaluator = new FlagEvaluator(store, metrics: metrics);

      await AssertTypedMatchAsync(evaluator, kind, "typed.fast", "typed.slow");
      await Assert.That(metrics.CaptureSnapshot().TotalEvaluations).IsEqualTo(2L);
   }

   [Test]
   [Arguments(FlagValueKind.Boolean)]
   [Arguments(FlagValueKind.Int32)]
   [Arguments(FlagValueKind.Int64)]
   [Arguments(FlagValueKind.Double)]
   [Arguments(FlagValueKind.Decimal)]
   [Arguments(FlagValueKind.String)]
   [Arguments(FlagValueKind.TimeSpan)]
   [Arguments(FlagValueKind.DateTimeOffset)]
   [Arguments(FlagValueKind.Json)]
   public async Task EvaluatorReturnsFlagNotFoundWithCallerDefaultForEveryTypedMethod(FlagValueKind kind)
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      switch (kind)
      {
         case FlagValueKind.Boolean:
         {
            var r = evaluator.EvaluateBool("missing", defaultValue: true);
            await Assert.That(r.Value).IsTrue();
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.FlagNotFound);
            break;
         }

         case FlagValueKind.Int32:
         {
            var r = evaluator.EvaluateInt32("missing", defaultValue: -99);
            await Assert.That(r.Value).IsEqualTo(-99);
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.FlagNotFound);
            break;
         }

         case FlagValueKind.Int64:
         {
            var r = evaluator.EvaluateInt64("missing", defaultValue: 9999999999L);
            await Assert.That(r.Value).IsEqualTo(9999999999L);
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.FlagNotFound);
            break;
         }

         case FlagValueKind.Double:
         {
            var r = evaluator.EvaluateDouble("missing", defaultValue: 1.25d);
            await Assert.That(r.Value).IsEqualTo(1.25d);
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.FlagNotFound);
            break;
         }

         case FlagValueKind.Decimal:
         {
            var r = evaluator.EvaluateDecimal("missing", defaultValue: 42.5m);
            await Assert.That(r.Value).IsEqualTo(42.5m);
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.FlagNotFound);
            break;
         }

         case FlagValueKind.String:
         {
            var r = evaluator.EvaluateString("missing", defaultValue: "fallback");
            await Assert.That(r.Value).IsEqualTo("fallback");
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.FlagNotFound);
            break;
         }

         case FlagValueKind.TimeSpan:
         {
            var r = evaluator.EvaluateTimeSpan("missing", defaultValue: TimeSpan.FromSeconds(12));
            await Assert.That(r.Value).IsEqualTo(TimeSpan.FromSeconds(12));
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.FlagNotFound);
            break;
         }

         case FlagValueKind.DateTimeOffset:
         {
            var dt = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero);
            var r = evaluator.EvaluateDateTimeOffset("missing", defaultValue: dt);
            await Assert.That(r.Value).IsEqualTo(dt);
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.FlagNotFound);
            break;
         }

         case FlagValueKind.Json:
         {
            var r = evaluator.EvaluateJson("missing", defaultJson: "{\"default\":true}");
            await Assert.That(r.Value).IsEqualTo("{\"default\":true}");
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.FlagNotFound);
            break;
         }
      }
   }

   [Test]
   [Arguments(FlagValueKind.Boolean)]
   [Arguments(FlagValueKind.Int32)]
   [Arguments(FlagValueKind.Int64)]
   [Arguments(FlagValueKind.Double)]
   [Arguments(FlagValueKind.Decimal)]
   [Arguments(FlagValueKind.String)]
   [Arguments(FlagValueKind.TimeSpan)]
   [Arguments(FlagValueKind.DateTimeOffset)]
   [Arguments(FlagValueKind.Json)]
   public async Task EvaluatorReturnsTypeMismatchWithCallerDefaultWhenStoredKindIsIncompatible(FlagValueKind requestedKind)
   {
      var store = new InMemoryFlagStore();
      var incompatible = requestedKind == FlagValueKind.Boolean
         ? FlagValue.FromString("not-a-bool")
         : FlagValue.True;

      await store.SetAsync(FlagDefinition.CreateValue("mismatch.key", incompatible));
      var evaluator = new FlagEvaluator(store);

      switch (requestedKind)
      {
         case FlagValueKind.Boolean:
         {
            var r = evaluator.EvaluateBool("mismatch.key", defaultValue: true);
            await Assert.That(r.Value).IsTrue();
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
            break;
         }

         case FlagValueKind.Int32:
         {
            var r = evaluator.EvaluateInt32("mismatch.key", defaultValue: 77);
            await Assert.That(r.Value).IsEqualTo(77);
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
            break;
         }

         case FlagValueKind.Int64:
         {
            var r = evaluator.EvaluateInt64("mismatch.key", defaultValue: 88L);
            await Assert.That(r.Value).IsEqualTo(88L);
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
            break;
         }

         case FlagValueKind.Double:
         {
            var r = evaluator.EvaluateDouble("mismatch.key", defaultValue: 3.5d);
            await Assert.That(r.Value).IsEqualTo(3.5d);
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
            break;
         }

         case FlagValueKind.Decimal:
         {
            var r = evaluator.EvaluateDecimal("mismatch.key", defaultValue: 9.99m);
            await Assert.That(r.Value).IsEqualTo(9.99m);
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
            break;
         }

         case FlagValueKind.String:
         {
            var r = evaluator.EvaluateString("mismatch.key", defaultValue: "def-str");
            await Assert.That(r.Value).IsEqualTo("def-str");
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
            break;
         }

         case FlagValueKind.TimeSpan:
         {
            var r = evaluator.EvaluateTimeSpan("mismatch.key", defaultValue: TimeSpan.FromMinutes(3));
            await Assert.That(r.Value).IsEqualTo(TimeSpan.FromMinutes(3));
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
            break;
         }

         case FlagValueKind.DateTimeOffset:
         {
            var dt = new DateTimeOffset(2026, 9, 9, 0, 0, 0, TimeSpan.Zero);
            var r = evaluator.EvaluateDateTimeOffset("mismatch.key", defaultValue: dt);
            await Assert.That(r.Value).IsEqualTo(dt);
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
            break;
         }

         case FlagValueKind.Json:
         {
            var r = evaluator.EvaluateJson("mismatch.key", defaultJson: "{\"safe\":1}");
            await Assert.That(r.Value).IsEqualTo("{\"safe\":1}");
            await Assert.That(r.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
            break;
         }
      }
   }

   [Test]
   public async Task EvaluateGenericJsonCoversValidMalformedMissingDisabledKillSwitchAndNullTypeInfo()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);
      var typeInfo = RateLimitJsonContext.Default.RateLimitConfig;
      var fallback = new RateLimitConfig(10, "default");

      await Assert.That(() => evaluator.EvaluateJson("any", null!, fallback)).Throws<ArgumentNullException>();

      var missing = evaluator.EvaluateJson("rl.missing", typeInfo, fallback);
      await Assert.That(missing.Reason).IsEqualTo(FlagEvaluationReason.FlagNotFound);
      await Assert.That(missing.Value).IsEqualTo(fallback);

      await store.SetAsync(FlagDefinition.CreateValue("rl.valid", FlagValue.FromJson("{\"RequestsPerSecond\":500,\"Strategy\":\"sliding\"}")));
      var valid = evaluator.EvaluateJson("rl.valid", typeInfo, fallback);
      await Assert.That(valid.Reason).IsEqualTo(FlagEvaluationReason.Fallthrough);
      await Assert.That(valid.Value).IsEqualTo(new RateLimitConfig(500, "sliding"));

      await store.SetAsync(FlagDefinition.CreateValue("rl.bad", FlagValue.FromJson("{not-valid-json")));
      var malformed = evaluator.EvaluateJson("rl.bad", typeInfo, fallback);
      await Assert.That(malformed.Reason).IsEqualTo(FlagEvaluationReason.TypeMismatch);
      await Assert.That(malformed.Value).IsEqualTo(fallback);

      await store.SetAsync(new FlagDefinition
      {
         Key = "rl.disabled",
         ValueKind = FlagValueKind.Json,
         Enabled = false,
         OffValue = FlagValue.None,
         FallthroughValue = FlagValue.FromJson("{\"RequestsPerSecond\":200,\"Strategy\":\"fixed\"}")
      });
      var disabled = evaluator.EvaluateJson("rl.disabled", typeInfo, fallback);
      await Assert.That(disabled.Reason).IsEqualTo(FlagEvaluationReason.Disabled);
      await Assert.That(disabled.Value).IsEqualTo(fallback);

      await store.SetGlobalKillSwitchAsync(true);
      var globalKilled = evaluator.EvaluateJson("rl.missing", typeInfo, fallback);
      await Assert.That(globalKilled.Reason).IsEqualTo(FlagEvaluationReason.GlobalKillSwitch);
      await Assert.That(globalKilled.Value).IsEqualTo(fallback);
   }

   private static async Task AssertTypedMatchAsync(
      FlagEvaluator evaluator,
      FlagValueKind kind,
      string fastKey,
      string slowKey)
   {
      switch (kind)
      {
         case FlagValueKind.Boolean:
         {
            var a = evaluator.EvaluateBool(fastKey);
            var b = evaluator.EvaluateBool(slowKey);
            await Assert.That(a.Value).IsEqualTo(b.Value);
            await Assert.That(a.Reason).IsEqualTo(FlagEvaluationReason.Fallthrough);
            await Assert.That(b.Reason).IsEqualTo(FlagEvaluationReason.Fallthrough);
            break;
         }

         case FlagValueKind.Int32:
         {
            var a = evaluator.EvaluateInt32(fastKey);
            var b = evaluator.EvaluateInt32(slowKey);
            await Assert.That(a.Value).IsEqualTo(b.Value);
            break;
         }

         case FlagValueKind.Int64:
         {
            var a = evaluator.EvaluateInt64(fastKey);
            var b = evaluator.EvaluateInt64(slowKey);
            await Assert.That(a.Value).IsEqualTo(b.Value);
            break;
         }

         case FlagValueKind.Double:
         {
            var a = evaluator.EvaluateDouble(fastKey);
            var b = evaluator.EvaluateDouble(slowKey);
            await Assert.That(a.Value).IsEqualTo(b.Value);
            break;
         }

         case FlagValueKind.Decimal:
         {
            var a = evaluator.EvaluateDecimal(fastKey);
            var b = evaluator.EvaluateDecimal(slowKey);
            await Assert.That(a.Value).IsEqualTo(b.Value);
            break;
         }

         case FlagValueKind.String:
         {
            var a = evaluator.EvaluateString(fastKey);
            var b = evaluator.EvaluateString(slowKey);
            await Assert.That(a.Value).IsEqualTo(b.Value);
            break;
         }

         case FlagValueKind.TimeSpan:
         {
            var a = evaluator.EvaluateTimeSpan(fastKey);
            var b = evaluator.EvaluateTimeSpan(slowKey);
            await Assert.That(a.Value).IsEqualTo(b.Value);
            break;
         }

         case FlagValueKind.DateTimeOffset:
         {
            var a = evaluator.EvaluateDateTimeOffset(fastKey);
            var b = evaluator.EvaluateDateTimeOffset(slowKey);
            await Assert.That(a.Value).IsEqualTo(b.Value);
            break;
         }

         case FlagValueKind.Json:
         {
            var a = evaluator.EvaluateJson(fastKey);
            var b = evaluator.EvaluateJson(slowKey);
            await Assert.That(a.Value).IsEqualTo(b.Value);
            break;
         }
      }
   }

   private static FlagValue CreateSampleValue(FlagValueKind kind)
      => kind switch
      {
         FlagValueKind.Boolean => FlagValue.True,
         FlagValueKind.Int32 => FlagValue.FromInt32(1024),
         FlagValueKind.Int64 => FlagValue.FromInt64(5_000_000_000L),
         FlagValueKind.Double => FlagValue.FromDouble(9.75d),
         FlagValueKind.Decimal => FlagValue.FromDecimal(decimal.Parse("1234.56", CultureInfo.InvariantCulture)),
         FlagValueKind.String => FlagValue.FromString("typed-eval"),
         FlagValueKind.TimeSpan => FlagValue.FromTimeSpan(TimeSpan.FromSeconds(45)),
         FlagValueKind.DateTimeOffset => FlagValue.FromDateTimeOffset(new DateTimeOffset(2026, 10, 20, 8, 30, 0, TimeSpan.Zero)),
         FlagValueKind.Json => FlagValue.FromJson("{\"k\":\"v\"}"),
         _ => FlagValue.None
      };

   private static FlagChangeEvent MakeEvent(string key, string reason)
      => new()
      {
         FlagKey = key,
         Namespace = "default",
         Kind = FlagChangeKind.Updated,
         Version = 1,
         Reason = reason,
         OccurredAtUtc = DateTimeOffset.UtcNow
      };
}
