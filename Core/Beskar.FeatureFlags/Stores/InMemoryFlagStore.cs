using System.Collections.Frozen;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Observability;

namespace Beskar.FeatureFlags.Stores;

/// <summary>
/// Lock-free read, copy-on-write mutable in-memory flag store backed by immutable <see cref="FrozenDictionary{TKey, TValue}"/> snapshots.
/// </summary>
public sealed class InMemoryFlagStore : IObservableFlagStore
{
   private readonly Lock _writeLock = new();
   private readonly Lock _observerLock = new();
   private readonly TimeProvider _timeProvider;
   private readonly FlagMetrics? _metrics;
   private readonly Dictionary<string, FlagDefinition> _mutableMap = new(StringComparer.Ordinal);
   private readonly List<IFlagChangeObserver> _observers = [];

   private FlagSnapshot _snapshot = FlagSnapshot.Empty;
   private long _snapshotVersion;
   private bool _globalKillSwitchActive;

   /// <summary>Initializes a new <see cref="InMemoryFlagStore"/>.</summary>
   public InMemoryFlagStore(
      IEnumerable<IFlagChangeObserver>? observers = null,
      TimeProvider? timeProvider = null,
      FlagMetrics? metrics = null,
      string name = "in-memory")
   {
      Name = name;
      _timeProvider = timeProvider ?? TimeProvider.System;
      _metrics = metrics;

      if (observers is not null)
      {
         _observers.AddRange(observers);
      }
   }

   /// <inheritdoc />
   public string Name { get; }

   /// <summary>Registers an additional observer invoked after every store mutation.</summary>
   public void AddObserver(IFlagChangeObserver observer)
   {
      ArgumentNullException.ThrowIfNull(observer);

      lock (_observerLock)
      {
         if (!_observers.Contains(observer))
         {
            _observers.Add(observer);
         }
      }
   }

   /// <summary>Removes a previously registered observer.</summary>
   public void RemoveObserver(IFlagChangeObserver observer)
   {
      ArgumentNullException.ThrowIfNull(observer);

      lock (_observerLock)
      {
         _observers.Remove(observer);
      }
   }

   /// <inheritdoc />
   public FlagSnapshot GetSnapshot()
      => Volatile.Read(ref _snapshot);

   /// <inheritdoc />
   public bool TryGet(string flagKey, out FlagDefinition? definition)
      => Volatile.Read(ref _snapshot).TryGet(flagKey, out definition);

   internal void SeedCacheSilently(FlagDefinition definition)
   {
      lock (_writeLock)
      {
         _mutableMap[definition.Key] = definition;
         PublishSnapshotLocked(_timeProvider.GetUtcNow());
      }
   }

   /// <inheritdoc />
   public async ValueTask<FlagDefinition> SetAsync(
      FlagDefinition definition,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(definition);
      ArgumentException.ThrowIfNullOrWhiteSpace(definition.Key);

      FlagChangeEvent change;
      FlagDefinition stamped;

      lock (_writeLock)
      {
         var existed = _mutableMap.TryGetValue(definition.Key, out var previous);
         var nextVersion = existed && previous is not null
            ? Math.Max(previous.Version + 1, definition.Version)
            : Math.Max(1L, definition.Version);

         var now = _timeProvider.GetUtcNow();
         stamped = definition.WithStamp(nextVersion, now, mutation.Actor ?? definition.UpdatedBy);
         _mutableMap[stamped.Key] = stamped;

         PublishSnapshotLocked(now);

         change = new FlagChangeEvent
         {
            FlagKey = stamped.Key,
            Namespace = stamped.Namespace,
            Kind = existed ? FlagChangeKind.Updated : FlagChangeKind.Created,
            Version = stamped.Version,
            Actor = mutation.Actor,
            Reason = mutation.Reason,
            Source = mutation.Source ?? "local",
            CorrelationId = mutation.CorrelationId,
            OccurredAtUtc = now,
            Previous = previous,
            Current = stamped,
            GlobalKillSwitchActive = _globalKillSwitchActive
         };
      }

      _metrics?.RecordMutation();
      await NotifyObserversAsync(change, ct).ConfigureAwait(false);

      return stamped;
   }

   /// <inheritdoc />
   public async ValueTask<bool> RemoveAsync(
      string flagKey,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(flagKey);

      FlagChangeEvent? change = null;

      lock (_writeLock)
      {
         if (!_mutableMap.Remove(flagKey, out var previous))
         {
            return false;
         }

         var now = _timeProvider.GetUtcNow();
         PublishSnapshotLocked(now);

         change = new FlagChangeEvent
         {
            FlagKey = flagKey,
            Namespace = previous.Namespace,
            Kind = FlagChangeKind.Deleted,
            Version = previous.Version + 1,
            Actor = mutation.Actor,
            Reason = mutation.Reason,
            Source = mutation.Source ?? "local",
            CorrelationId = mutation.CorrelationId,
            OccurredAtUtc = now,
            Previous = previous,
            Current = null,
            GlobalKillSwitchActive = _globalKillSwitchActive
         };
      }

      _metrics?.RecordMutation();
      await NotifyObserversAsync(change, ct).ConfigureAwait(false);

      return true;
   }

   /// <inheritdoc />
   public async ValueTask<FlagDefinition?> SetKillSwitchAsync(
      string flagKey,
      bool active,
      FlagValue? killSwitchValue = null,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(flagKey);

      FlagChangeEvent? change = null;
      FlagDefinition? updated = null;

      lock (_writeLock)
      {
         if (!_mutableMap.TryGetValue(flagKey, out var previous))
         {
            return null;
         }

         var now = _timeProvider.GetUtcNow();
         var nextVersion = previous.Version + 1;

         updated = previous
            .WithKillSwitch(active, killSwitchValue)
            .WithStamp(nextVersion, now, mutation.Actor);

         _mutableMap[flagKey] = updated;
         PublishSnapshotLocked(now);

         change = new FlagChangeEvent
         {
            FlagKey = flagKey,
            Namespace = updated.Namespace,
            Kind = FlagChangeKind.KillSwitchToggled,
            Version = updated.Version,
            Actor = mutation.Actor,
            Reason = mutation.Reason,
            Source = mutation.Source ?? "local",
            CorrelationId = mutation.CorrelationId,
            OccurredAtUtc = now,
            Previous = previous,
            Current = updated,
            GlobalKillSwitchActive = _globalKillSwitchActive
         };
      }

      _metrics?.RecordMutation();
      await NotifyObserversAsync(change, ct).ConfigureAwait(false);

      return updated;
   }

   /// <inheritdoc />
   public async ValueTask SetGlobalKillSwitchAsync(
      bool active,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      FlagChangeEvent change;

      lock (_writeLock)
      {
         var now = _timeProvider.GetUtcNow();
         _globalKillSwitchActive = active;

         PublishSnapshotLocked(now);

         change = new FlagChangeEvent
         {
            FlagKey = "*",
            Namespace = "*",
            Kind = FlagChangeKind.GlobalKillSwitchToggled,
            Version = _snapshotVersion,
            Actor = mutation.Actor,
            Reason = mutation.Reason,
            Source = mutation.Source ?? "local",
            CorrelationId = mutation.CorrelationId,
            OccurredAtUtc = now,
            Previous = null,
            Current = null,
            GlobalKillSwitchActive = active
         };
      }

      _metrics?.RecordMutation();
      await NotifyObserversAsync(change, ct).ConfigureAwait(false);
   }

   /// <inheritdoc />
   public async ValueTask<FlagDefinition?> SetPercentageRolloutAsync(
      string flagKey,
      double percentage,
      string? bucketAttribute = null,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(flagKey);

      FlagChangeEvent? change = null;
      FlagDefinition? updated = null;

      lock (_writeLock)
      {
         if (!_mutableMap.TryGetValue(flagKey, out var previous))
         {
            return null;
         }

         var now = _timeProvider.GetUtcNow();
         var nextVersion = previous.Version + 1;

         updated = previous
            .WithRolloutPercentage(percentage, bucketAttribute)
            .WithStamp(nextVersion, now, mutation.Actor);

         _mutableMap[flagKey] = updated;
         PublishSnapshotLocked(now);

         change = new FlagChangeEvent
         {
            FlagKey = flagKey,
            Namespace = updated.Namespace,
            Kind = FlagChangeKind.Updated,
            Version = updated.Version,
            Actor = mutation.Actor,
            Reason = mutation.Reason,
            Source = mutation.Source ?? "local",
            CorrelationId = mutation.CorrelationId,
            OccurredAtUtc = now,
            Previous = previous,
            Current = updated,
            GlobalKillSwitchActive = _globalKillSwitchActive
         };
      }

      _metrics?.RecordMutation();
      await NotifyObserversAsync(change, ct).ConfigureAwait(false);

      return updated;
   }

   /// <inheritdoc />
   public async ValueTask ReplaceAllAsync(
      IEnumerable<FlagDefinition> definitions,
      bool? globalKillSwitchActive = null,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(definitions);

      FlagChangeEvent change;

      lock (_writeLock)
      {
         var now = _timeProvider.GetUtcNow();
         _mutableMap.Clear();

         foreach (var def in definitions)
         {
            if (def is not null && !string.IsNullOrWhiteSpace(def.Key))
            {
               _mutableMap[def.Key] = def;
            }
         }

         if (globalKillSwitchActive.HasValue)
         {
            _globalKillSwitchActive = globalKillSwitchActive.Value;
         }

         PublishSnapshotLocked(now);

         change = new FlagChangeEvent
         {
            FlagKey = "*",
            Namespace = "*",
            Kind = FlagChangeKind.Reloaded,
            Version = _snapshotVersion,
            Actor = mutation.Actor,
            Reason = mutation.Reason,
            Source = mutation.Source ?? "local",
            CorrelationId = mutation.CorrelationId,
            OccurredAtUtc = now,
            Previous = null,
            Current = null,
            GlobalKillSwitchActive = _globalKillSwitchActive
         };
      }

      _metrics?.RecordMutation();
      await NotifyObserversAsync(change, ct).ConfigureAwait(false);
   }

   private void PublishSnapshotLocked(DateTimeOffset now)
   {
      _snapshotVersion++;
      var frozen = _mutableMap.ToFrozenDictionary(StringComparer.Ordinal);
      var next = new FlagSnapshot(_snapshotVersion, _globalKillSwitchActive, frozen, now);

      Volatile.Write(ref _snapshot, next);
   }

   private async ValueTask NotifyObserversAsync(FlagChangeEvent change, CancellationToken ct)
   {
      IFlagChangeObserver[] snapshot;

      lock (_observerLock)
      {
         if (_observers.Count == 0)
         {
            return;
         }

         snapshot = [.. _observers];
      }

      for (var i = 0; i < snapshot.Length; i++)
      {
         await snapshot[i].OnFlagChangedAsync(change, ct).ConfigureAwait(false);
      }
   }
}
