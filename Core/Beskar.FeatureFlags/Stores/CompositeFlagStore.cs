using System.Collections.Frozen;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Stores;

/// <summary>
/// Layered precedence flag store merging multiple <see cref="IFlagStore"/> sources (earliest layer wins) into a cached immutable snapshot.
/// </summary>
public sealed class CompositeFlagStore : IFlagStore
{
   private readonly IFlagStore[] _layers;
   private readonly Lock _mergeLock = new();
   private readonly TimeProvider _timeProvider;

   private FlagSnapshot _cachedSnapshot = FlagSnapshot.Empty;
   private long[] _lastLayerVersions;
   private long _mergedVersion;

   /// <summary>Initializes a new <see cref="CompositeFlagStore"/> where earlier stores in <paramref name="layers"/> take precedence over later ones.</summary>
   public CompositeFlagStore(IEnumerable<IFlagStore> layers, TimeProvider? timeProvider = null, string name = "composite")
   {
      ArgumentNullException.ThrowIfNull(layers);

      _layers = [.. layers];

      if (_layers.Length == 0)
      {
         throw new ArgumentException("At least one flag store layer is required.", nameof(layers));
      }

      Name = name;
      _timeProvider = timeProvider ?? TimeProvider.System;
      _lastLayerVersions = new long[_layers.Length];

      for (var i = 0; i < _lastLayerVersions.Length; i++)
      {
         _lastLayerVersions[i] = -1;
      }
   }

   /// <inheritdoc />
   public string Name { get; }

   /// <inheritdoc />
   public FlagSnapshot GetSnapshot()
   {
      if (IsCacheCurrent())
      {
         return Volatile.Read(ref _cachedSnapshot);
      }

      lock (_mergeLock)
      {
         if (IsCacheCurrent())
         {
            return _cachedSnapshot;
         }

         var merged = new Dictionary<string, FlagDefinition>(StringComparer.Ordinal);
         var anyGlobalKill = false;
         var versions = new long[_layers.Length];

         for (var i = _layers.Length - 1; i >= 0; i--)
         {
            var snap = _layers[i].GetSnapshot();
            versions[i] = snap.Version;

            if (snap.GlobalKillSwitchActive)
            {
               anyGlobalKill = true;
            }

            foreach (var pair in snap.Flags)
            {
               merged[pair.Key] = pair.Value;
            }
         }

         _mergedVersion++;
         var next = new FlagSnapshot(
            _mergedVersion,
            anyGlobalKill,
            merged.ToFrozenDictionary(StringComparer.Ordinal),
            _timeProvider.GetUtcNow());

         _lastLayerVersions = versions;
         Volatile.Write(ref _cachedSnapshot, next);

         return next;
      }
   }

   /// <inheritdoc />
   public bool TryGet(string flagKey, out FlagDefinition? definition)
      => GetSnapshot().TryGet(flagKey, out definition);

   private bool IsCacheCurrent()
   {
      var versions = Volatile.Read(ref _lastLayerVersions);

      for (var i = 0; i < _layers.Length; i++)
      {
         if (_layers[i].GetSnapshot().Version != versions[i])
         {
            return false;
         }
      }

      return true;
   }
}
