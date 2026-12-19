using System.Diagnostics.Metrics;
using Beskar.FeatureFlags.Contracts.Enums;

namespace Beskar.FeatureFlags.Observability;

/// <summary>
/// Lock-free evaluation metrics combining <see cref="Meter"/> OpenTelemetry counters with low-overhead atomic snapshots.
/// </summary>
public sealed class FlagMetrics : IDisposable
{
   /// <summary>OpenTelemetry meter name emitted by <c>Beskar.FeatureFlags</c>.</summary>
   public const string MeterName = "Beskar.FeatureFlags";

   private readonly Meter _meter;
   private readonly Counter<long> _evaluationsCounter;
   private readonly Counter<long> _killSwitchCounter;
   private readonly Counter<long> _mutationsCounter;

   private long _totalEvaluations;
   private long _ruleMatches;
   private long _rolloutEvaluations;
   private long _killSwitchHits;
   private long _missingFlags;
   private long _mutations;

   /// <summary>Initializes a new <see cref="FlagMetrics"/> collector.</summary>
   public FlagMetrics()
   {
      _meter = new Meter(MeterName, "1.0.0");
      _evaluationsCounter = _meter.CreateCounter<long>("beskar.feature_flags.evaluations", unit: "{evaluation}");
      _killSwitchCounter = _meter.CreateCounter<long>("beskar.feature_flags.kill_switch_hits", unit: "{hit}");
      _mutationsCounter = _meter.CreateCounter<long>("beskar.feature_flags.mutations", unit: "{mutation}");
   }

   internal Meter Meter => _meter;

   /// <summary>Records an evaluation outcome without allocations.</summary>
   public void RecordEvaluation(FlagEvaluationReason reason)
   {
      Interlocked.Increment(ref _totalEvaluations);

      if (_evaluationsCounter.Enabled)
      {
         _evaluationsCounter.Add(1);
      }

      switch (reason)
      {
         case FlagEvaluationReason.RuleMatch:
            Interlocked.Increment(ref _ruleMatches);
            break;

         case FlagEvaluationReason.PercentageRollout:
            Interlocked.Increment(ref _rolloutEvaluations);
            break;

         case FlagEvaluationReason.KillSwitch:
         case FlagEvaluationReason.GlobalKillSwitch:
            Interlocked.Increment(ref _killSwitchHits);

            if (_killSwitchCounter.Enabled)
            {
               _killSwitchCounter.Add(1);
            }

            break;

         case FlagEvaluationReason.FlagNotFound:
            Interlocked.Increment(ref _missingFlags);
            break;
      }
   }

   /// <summary>Records a store mutation.</summary>
   public void RecordMutation()
   {
      Interlocked.Increment(ref _mutations);

      if (_mutationsCounter.Enabled)
      {
         _mutationsCounter.Add(1);
      }
   }

   /// <summary>Captures a consistent read of atomic counters.</summary>
   public FlagMetricsSnapshot CaptureSnapshot()
      => new(
         Volatile.Read(ref _totalEvaluations),
         Volatile.Read(ref _ruleMatches),
         Volatile.Read(ref _rolloutEvaluations),
         Volatile.Read(ref _killSwitchHits),
         Volatile.Read(ref _missingFlags),
         Volatile.Read(ref _mutations));

   /// <inheritdoc />
   public void Dispose()
      => _meter.Dispose();
}
