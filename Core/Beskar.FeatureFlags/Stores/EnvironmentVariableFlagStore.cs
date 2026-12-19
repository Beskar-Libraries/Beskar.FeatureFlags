using System.Collections;
using System.Collections.Frozen;
using System.Globalization;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Stores;

/// <summary>
/// Read-only override store parsing environment variables prefixed with <c>BESKAR_FLAG_</c> (for 12-factor and container overrides).
/// Double underscores (<c>__</c>) map to dots (<c>.</c>) and single underscores (<c>_</c>) map to hyphens (<c>-</c>).
/// </summary>
public sealed class EnvironmentVariableFlagStore : IFlagStore
{
   /// <summary>Default environment variable prefix.</summary>
   public const string DefaultPrefix = "BESKAR_FLAG_";

   private readonly string _prefix;
   private readonly TimeProvider _timeProvider;

   private FlagSnapshot _snapshot;
   private long _version;

   /// <summary>Initializes a new <see cref="EnvironmentVariableFlagStore"/> and loads matching environment variables.</summary>
   public EnvironmentVariableFlagStore(
      string prefix = DefaultPrefix,
      TimeProvider? timeProvider = null)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

      _prefix = prefix;
      _timeProvider = timeProvider ?? TimeProvider.System;
      _snapshot = FlagSnapshot.Empty;

      Reload();
   }

   /// <inheritdoc />
   public string Name => $"env:{_prefix}";

   /// <inheritdoc />
   public FlagSnapshot GetSnapshot()
      => Volatile.Read(ref _snapshot);

   /// <inheritdoc />
   public bool TryGet(string flagKey, out FlagDefinition? definition)
      => Volatile.Read(ref _snapshot).TryGet(flagKey, out definition);

   /// <summary>Re-reads matching environment variables and swaps the immutable snapshot atomically.</summary>
   public void Reload()
   {
      var entries = new Dictionary<string, FlagDefinition>(StringComparer.Ordinal);
      var globalKill = false;
      var now = _timeProvider.GetUtcNow();

      foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
      {
         if (entry.Key is not string envKey || entry.Value is not string rawValue)
         {
            continue;
         }

         if (!envKey.StartsWith(_prefix, StringComparison.OrdinalIgnoreCase))
         {
            continue;
         }

         var suffix = envKey[_prefix.Length..];

         if (string.IsNullOrWhiteSpace(suffix))
         {
            continue;
         }

         if (string.Equals(suffix, "GLOBAL_KILL_SWITCH", StringComparison.OrdinalIgnoreCase))
         {
            globalKill = string.Equals(rawValue.Trim(), "true", StringComparison.OrdinalIgnoreCase)
               || string.Equals(rawValue.Trim(), "1", StringComparison.Ordinal);
            continue;
         }

         var flagKey = NormalizeKey(suffix);
         var parsed = ParseValue(rawValue);

         var def = parsed.Kind == FlagValueKind.Boolean && parsed.TryGetBoolean(out var enabled)
            ? FlagDefinition.CreateBoolean(flagKey, enabled, description: "Environment variable override")
            : FlagDefinition.CreateValue(flagKey, parsed, description: "Environment variable override");

         entries[flagKey] = def.WithStamp(1, now, "environment");
      }

      var version = Interlocked.Increment(ref _version);
      var snapshot = new FlagSnapshot(
         version,
         globalKill,
         entries.ToFrozenDictionary(StringComparer.Ordinal),
         now);

      Volatile.Write(ref _snapshot, snapshot);
   }

   internal static string NormalizeKey(string envSuffix)
   {
      var withDots = envSuffix.Replace("__", ".", StringComparison.Ordinal);
      var withHyphens = withDots.Replace('_', '-');
      return withHyphens.ToLowerInvariant();
   }

   private static FlagValue ParseValue(string rawValue)
   {
      var trimmed = rawValue.AsSpan().Trim();

      if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase))
      {
         return FlagValue.True;
      }

      if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
      {
         return FlagValue.False;
      }

      if (trimmed.Length >= 2 && ((trimmed[0] == '{' && trimmed[^1] == '}') || (trimmed[0] == '[' && trimmed[^1] == ']')))
      {
         return FlagValue.FromJson(trimmed.ToString());
      }

      if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv))
      {
         return FlagValue.FromInt32(iv);
      }

      if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lv))
      {
         return FlagValue.FromInt64(lv);
      }

      if (decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var dec))
      {
         return FlagValue.FromDecimal(dec);
      }

      if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var dv))
      {
         return FlagValue.FromDouble(dv);
      }

      if (trimmed.IndexOf('T') >= 0
         && DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
      {
         return FlagValue.FromDateTimeOffset(dto);
      }

      if (trimmed.IndexOf(':') >= 0
         && TimeSpan.TryParse(trimmed, CultureInfo.InvariantCulture, out var ts))
      {
         return FlagValue.FromTimeSpan(ts);
      }

      return FlagValue.FromString(rawValue);
   }
}
