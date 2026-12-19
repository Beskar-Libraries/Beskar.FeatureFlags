using System.Text.Json.Serialization.Metadata;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Interfaces;

/// <summary>
/// Hot-path evaluator resolving strongly-typed feature flags and live configuration values without reflection.
/// </summary>
public interface IFlagEvaluator
{
   /// <summary>Whether the global emergency kill switch is currently active.</summary>
   public bool IsGlobalKillSwitchActive { get; }

   /// <summary>Returns the current lock-free immutable snapshot.</summary>
   public FlagSnapshot GetSnapshot();

   /// <summary>Evaluates a raw <see cref="FlagValue"/> for <paramref name="flagKey"/>.</summary>
   public FlagEvaluation<FlagValue> EvaluateRaw(
      string flagKey,
      FlagValue defaultValue,
      FlagContext? context = null);

   /// <summary>Evaluates a boolean feature flag.</summary>
   public FlagEvaluation<bool> EvaluateBool(
      string flagKey,
      bool defaultValue = false,
      FlagContext? context = null);

   /// <summary>Evaluates a 32-bit integer live configuration flag.</summary>
   public FlagEvaluation<int> EvaluateInt32(
      string flagKey,
      int defaultValue = 0,
      FlagContext? context = null);

   /// <summary>Evaluates a 64-bit integer live configuration flag.</summary>
   public FlagEvaluation<long> EvaluateInt64(
      string flagKey,
      long defaultValue = 0,
      FlagContext? context = null);

   /// <summary>Evaluates a double-precision floating-point live configuration flag.</summary>
   public FlagEvaluation<double> EvaluateDouble(
      string flagKey,
      double defaultValue = 0d,
      FlagContext? context = null);

   /// <summary>Evaluates an exact decimal live configuration flag.</summary>
   public FlagEvaluation<decimal> EvaluateDecimal(
      string flagKey,
      decimal defaultValue = 0m,
      FlagContext? context = null);

   /// <summary>Evaluates a string live configuration flag.</summary>
   public FlagEvaluation<string> EvaluateString(
      string flagKey,
      string defaultValue = "",
      FlagContext? context = null);

   /// <summary>Evaluates a <see cref="TimeSpan"/> duration live configuration flag.</summary>
   public FlagEvaluation<TimeSpan> EvaluateTimeSpan(
      string flagKey,
      TimeSpan defaultValue = default,
      FlagContext? context = null);

   /// <summary>Evaluates a UTC <see cref="DateTimeOffset"/> live configuration flag.</summary>
   public FlagEvaluation<DateTimeOffset> EvaluateDateTimeOffset(
      string flagKey,
      DateTimeOffset defaultValue = default,
      FlagContext? context = null);

   /// <summary>Evaluates a raw JSON live configuration flag.</summary>
   public FlagEvaluation<string> EvaluateJson(
      string flagKey,
      string defaultJson = "{}",
      FlagContext? context = null);

   /// <summary>Evaluates and deserializes a structured JSON live configuration flag without reflection.</summary>
   public FlagEvaluation<T> EvaluateJson<T>(
      string flagKey,
      JsonTypeInfo<T> jsonTypeInfo,
      T defaultValue,
      FlagContext? context = null);
}
