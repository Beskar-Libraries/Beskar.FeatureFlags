using System.Collections.Frozen;

namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Lock-free immutable point-in-time snapshot of all flag definitions and global kill-switch state.
/// </summary>
public sealed class FlagSnapshot
{
   private static readonly FrozenDictionary<string, FlagDefinition> EmptyMap =
      new Dictionary<string, FlagDefinition>(StringComparer.Ordinal).ToFrozenDictionary(StringComparer.Ordinal);

   /// <summary>Shared empty snapshot.</summary>
   public static FlagSnapshot Empty { get; } = new(0, false, EmptyMap, DateTimeOffset.UnixEpoch);

   /// <summary>Initializes a new immutable snapshot.</summary>
   public FlagSnapshot(
      long version,
      bool globalKillSwitchActive,
      FrozenDictionary<string, FlagDefinition> flags,
      DateTimeOffset capturedAtUtc)
   {
      Version = version;
      GlobalKillSwitchActive = globalKillSwitchActive;
      Flags = flags;
      CapturedAtUtc = capturedAtUtc;
   }

   /// <summary>Monotonically increasing snapshot version.</summary>
   public long Version { get; }

   /// <summary>Whether the global emergency kill switch is engaged across all flags.</summary>
   public bool GlobalKillSwitchActive { get; }

   /// <summary>Frozen read-optimized map from flag key to immutable definition.</summary>
   public FrozenDictionary<string, FlagDefinition> Flags { get; }

   /// <summary>UTC timestamp when this snapshot was constructed.</summary>
   public DateTimeOffset CapturedAtUtc { get; }

   /// <summary>Total number of flags in this snapshot.</summary>
   public int Count => Flags.Count;

   /// <summary>Attempts to look up a flag definition by exact key without locking.</summary>
   public bool TryGet(string key, out FlagDefinition? definition)
      => Flags.TryGetValue(key, out definition);

   /// <summary>Attempts to look up a flag definition by span key without allocating a string.</summary>
   public bool TryGet(ReadOnlySpan<char> key, out FlagDefinition? definition)
      => Flags.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(key, out definition);
}
