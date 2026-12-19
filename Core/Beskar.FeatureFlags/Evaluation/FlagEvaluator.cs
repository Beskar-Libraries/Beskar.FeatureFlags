using System.Runtime.CompilerServices;
using System.Text.Json.Serialization.Metadata;
using Beskar.FeatureFlags.Bucketing;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Observability;

namespace Beskar.FeatureFlags.Evaluation;

/// <summary>
/// Ultra-fast lock-free feature flag and live configuration evaluator operating over immutable <see cref="FlagSnapshot"/>s.
/// </summary>
public sealed class FlagEvaluator : IFlagEvaluator
{
   private const int MaxPrerequisiteDepth = 8;

   private readonly IFlagStore _store;
   private readonly IFlagBucketer _bucketer;
   private readonly IFlagContextEnricher[] _enrichers;
   private readonly TimeProvider _timeProvider;
   private readonly FlagMetrics? _metrics;

   /// <summary>Initializes a new <see cref="FlagEvaluator"/>.</summary>
   public FlagEvaluator(
      IFlagStore store,
      IFlagBucketer? bucketer = null,
      IEnumerable<IFlagContextEnricher>? enrichers = null,
      TimeProvider? timeProvider = null,
      FlagMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(store);

      _store = store;
      _bucketer = bucketer ?? MurmurFnvFlagBucketer.Shared;
      _enrichers = enrichers is not null ? [.. enrichers] : [];
      _timeProvider = timeProvider ?? TimeProvider.System;
      _metrics = metrics;
   }

   /// <inheritdoc />
   public bool IsGlobalKillSwitchActive => _store.GetSnapshot().GlobalKillSwitchActive;

   /// <inheritdoc />
   public FlagSnapshot GetSnapshot() => _store.GetSnapshot();

   /// <inheritdoc />
   public FlagEvaluation<FlagValue> EvaluateRaw(
      string flagKey,
      FlagValue defaultValue,
      FlagContext? context = null)
   {
      ArgumentNullException.ThrowIfNull(flagKey);

      var snapshot = _store.GetSnapshot();

      if (!snapshot.GlobalKillSwitchActive
         && snapshot.TryGet(flagKey, out var fastDef)
         && fastDef is not null
         && fastDef.IsFastFallthrough)
      {
         var fastVal = fastDef.FallthroughValue.HasValue ? fastDef.FallthroughValue : defaultValue;
         _metrics?.RecordEvaluation(FlagEvaluationReason.Fallthrough);
         return new(flagKey, fastVal, FlagEvaluationReason.Fallthrough, fastDef.FallthroughVariantKey, null, fastDef.Version);
      }

      var effectiveContext = ResolveContext(context);
      var result = EvaluateInternal(snapshot, flagKey, defaultValue, effectiveContext, depth: 0);

      _metrics?.RecordEvaluation(result.Reason);
      return result;
   }

   /// <inheritdoc />
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public FlagEvaluation<bool> EvaluateBool(
      string flagKey,
      bool defaultValue = false,
      FlagContext? context = null)
   {
      var snapshot = _store.GetSnapshot();

      if (!snapshot.GlobalKillSwitchActive
         && snapshot.TryGet(flagKey, out var fastDef)
         && fastDef is not null
         && fastDef.IsFastFallthrough
         && fastDef.FallthroughValue.TryGetBoolean(out var fastBool))
      {
         _metrics?.RecordEvaluation(FlagEvaluationReason.Fallthrough);
         return new(flagKey, fastBool, FlagEvaluationReason.Fallthrough, fastDef.FallthroughVariantKey, null, fastDef.Version);
      }

      var raw = EvaluateRaw(flagKey, FlagValue.FromBoolean(defaultValue), context);

      if (raw.Value.TryGetBoolean(out var value))
      {
         return new(raw.FlagKey, value, raw.Reason, raw.VariantKey, raw.RuleId, raw.FlagVersion);
      }

      return new(raw.FlagKey, defaultValue, FlagEvaluationReason.TypeMismatch, raw.VariantKey, raw.RuleId, raw.FlagVersion);
   }

   /// <inheritdoc />
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public FlagEvaluation<int> EvaluateInt32(
      string flagKey,
      int defaultValue = 0,
      FlagContext? context = null)
   {
      var snapshot = _store.GetSnapshot();

      if (!snapshot.GlobalKillSwitchActive
         && snapshot.TryGet(flagKey, out var fastDef)
         && fastDef is not null
         && fastDef.IsFastFallthrough
         && fastDef.FallthroughValue.TryGetInt32(out var fastInt))
      {
         _metrics?.RecordEvaluation(FlagEvaluationReason.Fallthrough);
         return new(flagKey, fastInt, FlagEvaluationReason.Fallthrough, fastDef.FallthroughVariantKey, null, fastDef.Version);
      }

      var raw = EvaluateRaw(flagKey, FlagValue.FromInt32(defaultValue), context);

      if (raw.Value.TryGetInt32(out var value))
      {
         return new(raw.FlagKey, value, raw.Reason, raw.VariantKey, raw.RuleId, raw.FlagVersion);
      }

      return new(raw.FlagKey, defaultValue, FlagEvaluationReason.TypeMismatch, raw.VariantKey, raw.RuleId, raw.FlagVersion);
   }

   /// <inheritdoc />
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public FlagEvaluation<long> EvaluateInt64(
      string flagKey,
      long defaultValue = 0,
      FlagContext? context = null)
   {
      var snapshot = _store.GetSnapshot();

      if (!snapshot.GlobalKillSwitchActive
         && snapshot.TryGet(flagKey, out var fastDef)
         && fastDef is not null
         && fastDef.IsFastFallthrough
         && fastDef.FallthroughValue.TryGetInt64(out var fastLong))
      {
         _metrics?.RecordEvaluation(FlagEvaluationReason.Fallthrough);
         return new(flagKey, fastLong, FlagEvaluationReason.Fallthrough, fastDef.FallthroughVariantKey, null, fastDef.Version);
      }

      var raw = EvaluateRaw(flagKey, FlagValue.FromInt64(defaultValue), context);

      if (raw.Value.TryGetInt64(out var value))
      {
         return new(raw.FlagKey, value, raw.Reason, raw.VariantKey, raw.RuleId, raw.FlagVersion);
      }

      return new(raw.FlagKey, defaultValue, FlagEvaluationReason.TypeMismatch, raw.VariantKey, raw.RuleId, raw.FlagVersion);
   }

   /// <inheritdoc />
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public FlagEvaluation<double> EvaluateDouble(
      string flagKey,
      double defaultValue = 0d,
      FlagContext? context = null)
   {
      var snapshot = _store.GetSnapshot();

      if (!snapshot.GlobalKillSwitchActive
         && snapshot.TryGet(flagKey, out var fastDef)
         && fastDef is not null
         && fastDef.IsFastFallthrough
         && fastDef.FallthroughValue.TryGetDouble(out var fastDouble))
      {
         _metrics?.RecordEvaluation(FlagEvaluationReason.Fallthrough);
         return new(flagKey, fastDouble, FlagEvaluationReason.Fallthrough, fastDef.FallthroughVariantKey, null, fastDef.Version);
      }

      var raw = EvaluateRaw(flagKey, FlagValue.FromDouble(defaultValue), context);

      if (raw.Value.TryGetDouble(out var value))
      {
         return new(raw.FlagKey, value, raw.Reason, raw.VariantKey, raw.RuleId, raw.FlagVersion);
      }

      return new(raw.FlagKey, defaultValue, FlagEvaluationReason.TypeMismatch, raw.VariantKey, raw.RuleId, raw.FlagVersion);
   }

   /// <inheritdoc />
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public FlagEvaluation<decimal> EvaluateDecimal(
      string flagKey,
      decimal defaultValue = 0m,
      FlagContext? context = null)
   {
      var snapshot = _store.GetSnapshot();

      if (!snapshot.GlobalKillSwitchActive
         && snapshot.TryGet(flagKey, out var fastDef)
         && fastDef is not null
         && fastDef.IsFastFallthrough
         && fastDef.FallthroughValue.TryGetDecimal(out var fastDecimal))
      {
         _metrics?.RecordEvaluation(FlagEvaluationReason.Fallthrough);
         return new(flagKey, fastDecimal, FlagEvaluationReason.Fallthrough, fastDef.FallthroughVariantKey, null, fastDef.Version);
      }

      var raw = EvaluateRaw(flagKey, FlagValue.FromDecimal(defaultValue), context);

      if (raw.Value.TryGetDecimal(out var value))
      {
         return new(raw.FlagKey, value, raw.Reason, raw.VariantKey, raw.RuleId, raw.FlagVersion);
      }

      return new(raw.FlagKey, defaultValue, FlagEvaluationReason.TypeMismatch, raw.VariantKey, raw.RuleId, raw.FlagVersion);
   }

   /// <inheritdoc />
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public FlagEvaluation<string> EvaluateString(
      string flagKey,
      string defaultValue = "",
      FlagContext? context = null)
   {
      var snapshot = _store.GetSnapshot();

      if (!snapshot.GlobalKillSwitchActive
         && snapshot.TryGet(flagKey, out var fastDef)
         && fastDef is not null
         && fastDef.IsFastFallthrough
         && fastDef.FallthroughValue.TryGetString(out var fastString))
      {
         _metrics?.RecordEvaluation(FlagEvaluationReason.Fallthrough);
         return new(flagKey, fastString, FlagEvaluationReason.Fallthrough, fastDef.FallthroughVariantKey, null, fastDef.Version);
      }

      var raw = EvaluateRaw(flagKey, FlagValue.FromString(defaultValue), context);

      if (raw.Value.TryGetString(out var value))
      {
         return new(raw.FlagKey, value, raw.Reason, raw.VariantKey, raw.RuleId, raw.FlagVersion);
      }

      return new(raw.FlagKey, defaultValue, FlagEvaluationReason.TypeMismatch, raw.VariantKey, raw.RuleId, raw.FlagVersion);
   }

   /// <inheritdoc />
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public FlagEvaluation<TimeSpan> EvaluateTimeSpan(
      string flagKey,
      TimeSpan defaultValue = default,
      FlagContext? context = null)
   {
      var snapshot = _store.GetSnapshot();

      if (!snapshot.GlobalKillSwitchActive
         && snapshot.TryGet(flagKey, out var fastDef)
         && fastDef is not null
         && fastDef.IsFastFallthrough
         && fastDef.FallthroughValue.TryGetTimeSpan(out var fastTimeSpan))
      {
         _metrics?.RecordEvaluation(FlagEvaluationReason.Fallthrough);
         return new(flagKey, fastTimeSpan, FlagEvaluationReason.Fallthrough, fastDef.FallthroughVariantKey, null, fastDef.Version);
      }

      var raw = EvaluateRaw(flagKey, FlagValue.FromTimeSpan(defaultValue), context);

      if (raw.Value.TryGetTimeSpan(out var value))
      {
         return new(raw.FlagKey, value, raw.Reason, raw.VariantKey, raw.RuleId, raw.FlagVersion);
      }

      return new(raw.FlagKey, defaultValue, FlagEvaluationReason.TypeMismatch, raw.VariantKey, raw.RuleId, raw.FlagVersion);
   }

   /// <inheritdoc />
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public FlagEvaluation<DateTimeOffset> EvaluateDateTimeOffset(
      string flagKey,
      DateTimeOffset defaultValue = default,
      FlagContext? context = null)
   {
      var snapshot = _store.GetSnapshot();

      if (!snapshot.GlobalKillSwitchActive
         && snapshot.TryGet(flagKey, out var fastDef)
         && fastDef is not null
         && fastDef.IsFastFallthrough
         && fastDef.FallthroughValue.TryGetDateTimeOffset(out var fastDto))
      {
         _metrics?.RecordEvaluation(FlagEvaluationReason.Fallthrough);
         return new(flagKey, fastDto, FlagEvaluationReason.Fallthrough, fastDef.FallthroughVariantKey, null, fastDef.Version);
      }

      var raw = EvaluateRaw(flagKey, FlagValue.FromDateTimeOffset(defaultValue), context);

      if (raw.Value.TryGetDateTimeOffset(out var value))
      {
         return new(raw.FlagKey, value, raw.Reason, raw.VariantKey, raw.RuleId, raw.FlagVersion);
      }

      return new(raw.FlagKey, defaultValue, FlagEvaluationReason.TypeMismatch, raw.VariantKey, raw.RuleId, raw.FlagVersion);
   }

   /// <inheritdoc />
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public FlagEvaluation<string> EvaluateJson(
      string flagKey,
      string defaultJson = "{}",
      FlagContext? context = null)
   {
      var snapshot = _store.GetSnapshot();

      if (!snapshot.GlobalKillSwitchActive
         && snapshot.TryGet(flagKey, out var fastDef)
         && fastDef is not null
         && fastDef.IsFastFallthrough
         && fastDef.FallthroughValue.TryGetJson(out var fastJson))
      {
         _metrics?.RecordEvaluation(FlagEvaluationReason.Fallthrough);
         return new(flagKey, fastJson, FlagEvaluationReason.Fallthrough, fastDef.FallthroughVariantKey, null, fastDef.Version);
      }

      var raw = EvaluateRaw(flagKey, FlagValue.FromJson(defaultJson), context);

      if (raw.Value.TryGetJson(out var value))
      {
         return new(raw.FlagKey, value, raw.Reason, raw.VariantKey, raw.RuleId, raw.FlagVersion);
      }

      return new(raw.FlagKey, defaultJson, FlagEvaluationReason.TypeMismatch, raw.VariantKey, raw.RuleId, raw.FlagVersion);
   }

   /// <inheritdoc />
   public FlagEvaluation<T> EvaluateJson<T>(
      string flagKey,
      JsonTypeInfo<T> jsonTypeInfo,
      T defaultValue,
      FlagContext? context = null)
   {
      ArgumentNullException.ThrowIfNull(jsonTypeInfo);

      var raw = EvaluateRaw(flagKey, FlagValue.None, context);

      if (raw.Value.HasValue && raw.Value.TryDeserializeJson(jsonTypeInfo, out var parsed) && parsed is not null)
      {
         return new(raw.FlagKey, parsed, raw.Reason, raw.VariantKey, raw.RuleId, raw.FlagVersion);
      }

      if (!raw.Value.HasValue
         && raw.Reason is FlagEvaluationReason.FlagNotFound
            or FlagEvaluationReason.GlobalKillSwitch
            or FlagEvaluationReason.KillSwitch
            or FlagEvaluationReason.Disabled
            or FlagEvaluationReason.ScheduleInactive
            or FlagEvaluationReason.PrerequisiteFailed)
      {
         return new(raw.FlagKey, defaultValue, raw.Reason, raw.VariantKey, raw.RuleId, raw.FlagVersion);
      }

      return new(raw.FlagKey, defaultValue, FlagEvaluationReason.TypeMismatch, raw.VariantKey, raw.RuleId, raw.FlagVersion);
   }

   private FlagContext ResolveContext(FlagContext? explicitContext)
   {
      var current = explicitContext ?? FlagAmbientContext.Current ?? FlagContext.Empty;

      for (var i = 0; i < _enrichers.Length; i++)
      {
         current = _enrichers[i].Enrich(current);
      }

      return current;
   }

   private FlagEvaluation<FlagValue> EvaluateInternal(
      FlagSnapshot snapshot,
      string flagKey,
      FlagValue defaultValue,
      FlagContext context,
      int depth)
   {
      if (snapshot.GlobalKillSwitchActive)
      {
         if (snapshot.TryGet(flagKey, out var killedDef) && killedDef is not null)
         {
            var safeValue = killedDef.KillSwitchValue.HasValue ? killedDef.KillSwitchValue : defaultValue;
            return new(flagKey, safeValue, FlagEvaluationReason.GlobalKillSwitch, "kill-switch", null, killedDef.Version);
         }

         return new(flagKey, defaultValue, FlagEvaluationReason.GlobalKillSwitch, "kill-switch", null, snapshot.Version);
      }

      if (!snapshot.TryGet(flagKey, out var definition) || definition is null)
      {
         return new(flagKey, defaultValue, FlagEvaluationReason.FlagNotFound);
      }

      if (definition.KillSwitchActive)
      {
         var safeValue = definition.KillSwitchValue.HasValue ? definition.KillSwitchValue : defaultValue;
         return new(flagKey, safeValue, FlagEvaluationReason.KillSwitch, "kill-switch", null, definition.Version);
      }

      if (!definition.Enabled)
      {
         var offValue = definition.OffValue.HasValue ? definition.OffValue : defaultValue;
         return new(flagKey, offValue, FlagEvaluationReason.Disabled, "off", null, definition.Version);
      }

      if (definition.Schedule.HasValue && !definition.Schedule.Value.IsActiveAt(_timeProvider.GetUtcNow()))
      {
         var offValue = definition.OffValue.HasValue ? definition.OffValue : defaultValue;
         return new(flagKey, offValue, FlagEvaluationReason.ScheduleInactive, "off", null, definition.Version);
      }

      if (definition.Prerequisites.Count > 0)
      {
         if (depth >= MaxPrerequisiteDepth || !EvaluatePrerequisites(snapshot, definition, context, depth))
         {
            var offValue = definition.OffValue.HasValue ? definition.OffValue : defaultValue;
            return new(flagKey, offValue, FlagEvaluationReason.PrerequisiteFailed, "off", null, definition.Version);
         }
      }

      var rules = definition.Rules;

      for (var i = 0; i < rules.Count; i++)
      {
         var rule = rules[i];

         if (!FlagRuleEvaluator.MatchesRule(rule, context))
         {
            continue;
         }

         if (rule.RolloutVariants is { Count: > 0 })
         {
            if (FlagRuleEvaluator.TrySelectVariant(
               definition,
               rule.RolloutVariants,
               rule.BucketAttribute,
               context,
               _bucketer,
               out var variant)
               && variant is not null)
            {
               return new(
                  flagKey,
                  variant.Value,
                  FlagEvaluationReason.PercentageRollout,
                  variant.VariantKey,
                  rule.Id,
                  definition.Version);
            }

            continue;
         }

         if (rule.RolloutBasisPoints.HasValue)
         {
            if (FlagRuleEvaluator.IsInsideRollout(
                   definition,
                   rule.RolloutBasisPoints.Value,
                   rule.BucketAttribute,
                   context,
                   _bucketer))
            {
               return new(
                  flagKey,
                  rule.ServeValue.HasValue ? rule.ServeValue : definition.FallthroughValue,
                  FlagEvaluationReason.PercentageRollout,
                  rule.VariantKey,
                  rule.Id,
                  definition.Version);
            }

            continue;
         }

         return new(
            flagKey,
            rule.ServeValue.HasValue ? rule.ServeValue : definition.FallthroughValue,
            FlagEvaluationReason.RuleMatch,
            rule.VariantKey,
            rule.Id,
            definition.Version);
      }

      if (definition.FallthroughVariants is { Count: > 0 })
      {
         if (FlagRuleEvaluator.TrySelectVariant(
                definition,
                definition.FallthroughVariants,
                null,
                context,
                _bucketer,
                out var variant)
            && variant is not null)
         {
            return new(
               flagKey,
               variant.Value,
               FlagEvaluationReason.PercentageRollout,
               variant.VariantKey,
               null,
               definition.Version);
         }

         var offValue = definition.OffValue.HasValue ? definition.OffValue : defaultValue;
         return new(flagKey, offValue, FlagEvaluationReason.Fallthrough, "off", null, definition.Version);
      }

      if (definition.FallthroughRolloutBasisPoints.HasValue)
      {
         if (FlagRuleEvaluator.IsInsideRollout(
                definition,
                definition.FallthroughRolloutBasisPoints.Value,
                null,
                context,
                _bucketer))
         {
            var onValue = definition.FallthroughValue.HasValue ? definition.FallthroughValue : defaultValue;
            return new(
               flagKey,
               onValue,
               FlagEvaluationReason.PercentageRollout,
               definition.FallthroughVariantKey ?? "rollout",
               null,
               definition.Version);
         }

         var offValue = definition.OffValue.HasValue ? definition.OffValue : defaultValue;
         return new(flagKey, offValue, FlagEvaluationReason.PercentageRollout, "off", null, definition.Version);
      }

      var finalValue = definition.FallthroughValue.HasValue ? definition.FallthroughValue : defaultValue;
      return new(flagKey, finalValue, FlagEvaluationReason.Fallthrough, definition.FallthroughVariantKey, null, definition.Version);
   }

   private bool EvaluatePrerequisites(
      FlagSnapshot snapshot,
      FlagDefinition definition,
      FlagContext context,
      int depth)
   {
      var prereqs = definition.Prerequisites;

      for (var i = 0; i < prereqs.Count; i++)
      {
         var prereq = prereqs[i];
         var eval = EvaluateInternal(snapshot, prereq.FlagKey, FlagValue.None, context, depth + 1);

         if (eval.Reason is FlagEvaluationReason.FlagNotFound or FlagEvaluationReason.KillSwitch or FlagEvaluationReason.GlobalKillSwitch)
         {
            return false;
         }

         if (eval.Value != prereq.ExpectedValue)
         {
            return false;
         }
      }

      return true;
   }
}
