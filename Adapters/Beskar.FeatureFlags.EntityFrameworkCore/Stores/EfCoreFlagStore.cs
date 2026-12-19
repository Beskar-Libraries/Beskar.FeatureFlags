using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.EntityFrameworkCore.Entities;
using Beskar.FeatureFlags.EntityFrameworkCore.Mapping;
using Beskar.FeatureFlags.EntityFrameworkCore.Options;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Stores;

/// <summary>
/// Entity Framework Core flag store combining durable relational storage (any EF Core provider) with lock-free in-memory <c>FrozenDictionary</c> reads.
/// Supports startup hydration, lightweight revision-checked refresh/polling, direct database queries, and live observer pipelines (MQTT + Beskar.Audit).
/// </summary>
public sealed class EfCoreFlagStore<TContext> : IObservableFlagStore, IAsyncDisposable, IDisposable
   where TContext : DbContext
{
   private readonly IDbContextFactory<TContext>? _contextFactory;
   private readonly IServiceScopeFactory? _scopeFactory;
   private readonly FlagEfCoreOptions _options;
   private readonly TimeProvider _timeProvider;
   private readonly InMemoryFlagStore _cache;
   private readonly SemaphoreSlim _writeGate = new(1, 1);

   private CancellationTokenSource? _pollCts;
   private Task? _pollTask;
   private long _lastObservedDbVersion = -1;
   private int _disposed;

   /// <summary>Initializes an <see cref="EfCoreFlagStore{TContext}"/> backed by an <see cref="IDbContextFactory{TContext}"/>.</summary>
   public EfCoreFlagStore(
      IDbContextFactory<TContext> contextFactory,
      FlagEfCoreOptions? options = null,
      IEnumerable<IFlagChangeObserver>? observers = null,
      TimeProvider? timeProvider = null,
      FlagMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(contextFactory);

      _contextFactory = contextFactory;
      _options = options ?? new FlagEfCoreOptions();
      _timeProvider = timeProvider ?? TimeProvider.System;
      _cache = new InMemoryFlagStore(observers, _timeProvider, metrics, name: $"efcore:{typeof(TContext).Name}");
   }

   /// <summary>Initializes an <see cref="EfCoreFlagStore{TContext}"/> resolving scoped <typeparamref name="TContext"/> instances via <see cref="IServiceScopeFactory"/>.</summary>
   public EfCoreFlagStore(
      IServiceScopeFactory scopeFactory,
      FlagEfCoreOptions? options = null,
      IEnumerable<IFlagChangeObserver>? observers = null,
      TimeProvider? timeProvider = null,
      FlagMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(scopeFactory);

      _scopeFactory = scopeFactory;
      _options = options ?? new FlagEfCoreOptions();
      _timeProvider = timeProvider ?? TimeProvider.System;
      _cache = new InMemoryFlagStore(observers, _timeProvider, metrics, name: $"efcore:{typeof(TContext).Name}");
   }

   /// <inheritdoc />
   public string Name => _cache.Name;

   /// <summary>Last observed database <see cref="FlagSystemStateEntity.StateVersion"/>.</summary>
   public long LastObservedDatabaseVersion => Volatile.Read(ref _lastObservedDbVersion);

   /// <inheritdoc />
   public void AddObserver(IFlagChangeObserver observer)
      => _cache.AddObserver(observer);

   /// <inheritdoc />
   public void RemoveObserver(IFlagChangeObserver observer)
      => _cache.RemoveObserver(observer);

   /// <inheritdoc />
   public FlagSnapshot GetSnapshot()
      => _cache.GetSnapshot();

   /// <inheritdoc />
   public bool TryGet(string flagKey, out FlagDefinition? definition)
      => _cache.TryGet(flagKey, out definition);

   /// <summary>
   /// Hydrates the lock-free in-memory snapshot from the database and starts optional background polling when <see cref="FlagEfCoreOptions.PollInterval"/> is set.
   /// </summary>
   public async ValueTask InitializeAsync(CancellationToken ct = default)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      await RefreshFromDatabaseAsync(force: true, ct).ConfigureAwait(false);

      if (_options.PollInterval is { TotalMilliseconds: > 0 } interval && _pollTask is null)
      {
         _pollCts = new CancellationTokenSource();
         _pollTask = RunPollingLoopAsync(interval, _pollCts.Token);
      }
   }

   /// <summary>
   /// Checks the single-row database revision and refreshes the lock-free in-memory snapshot if any external changes occurred.
   /// Returns <c>true</c> if the snapshot was reloaded from the database, or <c>false</c> if already up to date.
   /// </summary>
   public async ValueTask<bool> RefreshFromDatabaseAsync(bool force = false, CancellationToken ct = default)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      await _writeGate.WaitAsync(ct).ConfigureAwait(false);

      try
      {
         await using var lease = await RentContextAsync(ct).ConfigureAwait(false);
         var db = lease.Context;

         var state = await db.Set<FlagSystemStateEntity>()
            .AsNoTracking()
            .FirstOrDefaultAsync(static x => x.Id == FlagSystemStateEntity.DefaultRowId, ct)
            .ConfigureAwait(false);

         var dbVersion = state?.StateVersion ?? 0L;

         if (!force && dbVersion == Volatile.Read(ref _lastObservedDbVersion))
         {
            return false;
         }

         var rows = await db.Set<FlagRecordEntity>()
            .AsNoTracking()
            .ToListAsync(ct)
            .ConfigureAwait(false);

         var definitions = new List<FlagDefinition>(rows.Count);

         for (var i = 0; i < rows.Count; i++)
         {
            if (FlagEntityMapper.TryToDefinition(rows[i], out var def) && def is not null)
            {
               definitions.Add(def);
            }
         }

         var globalKill = state?.GlobalKillSwitchActive ?? false;

         await _cache.ReplaceAllAsync(
            definitions,
            globalKill,
            FlagMutationContext.By("efcore", "Refreshed snapshot from database", "efcore:refresh"),
            ct).ConfigureAwait(false);

         Volatile.Write(ref _lastObservedDbVersion, dbVersion);
         return true;
      }
      finally
      {
         _writeGate.Release();
      }
   }

   /// <summary>Queries all persisted flag definitions directly from the relational database.</summary>
   public async ValueTask<IReadOnlyList<FlagDefinition>> LoadAllFromDatabaseAsync(CancellationToken ct = default)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      await using var lease = await RentContextAsync(ct).ConfigureAwait(false);
      var rows = await lease.Context.Set<FlagRecordEntity>()
         .AsNoTracking()
         .OrderBy(static x => x.Key)
         .ToListAsync(ct)
         .ConfigureAwait(false);

      var result = new List<FlagDefinition>(rows.Count);

      for (var i = 0; i < rows.Count; i++)
      {
         if (FlagEntityMapper.TryToDefinition(rows[i], out var def) && def is not null)
         {
            result.Add(def);
         }
      }

      return result;
   }

   /// <summary>Queries a single persisted flag definition directly from the relational database.</summary>
   public async ValueTask<FlagDefinition?> FindInDatabaseAsync(string flagKey, CancellationToken ct = default)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(flagKey);
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      await using var lease = await RentContextAsync(ct).ConfigureAwait(false);
      var row = await lease.Context.Set<FlagRecordEntity>()
         .AsNoTracking()
         .FirstOrDefaultAsync(x => x.Key == flagKey, ct)
         .ConfigureAwait(false);

      return row is not null && FlagEntityMapper.TryToDefinition(row, out var def)
         ? def
         : null;
   }

   /// <inheritdoc />
   public async ValueTask<FlagDefinition> SetAsync(
      FlagDefinition definition,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(definition);
      ArgumentException.ThrowIfNullOrWhiteSpace(definition.Key);
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      if (ShouldSkipDbWrite(mutation))
      {
         return await _cache.SetAsync(definition, mutation, ct).ConfigureAwait(false);
      }

      await _writeGate.WaitAsync(ct).ConfigureAwait(false);

      try
      {
         var now = _timeProvider.GetUtcNow();

         await using var lease = await RentContextAsync(ct).ConfigureAwait(false);
         var db = lease.Context;

         var existing = await db.Set<FlagRecordEntity>()
            .FirstOrDefaultAsync(x => x.Key == definition.Key, ct)
            .ConfigureAwait(false);

         var nextVersion = existing is not null
            ? Math.Max(existing.Version + 1, definition.Version)
            : Math.Max(1L, definition.Version);

         var stamped = definition.WithStamp(nextVersion, now, mutation.Actor ?? definition.UpdatedBy);

         if (existing is null)
         {
            db.Set<FlagRecordEntity>().Add(FlagEntityMapper.ToEntity(stamped));
         }
         else
         {
            FlagEntityMapper.ApplyToEntity(existing, stamped);
         }

         var (prevStateVersion, newStateVersion) = await BumpStateVersionAsync(
            db,
            globalKillSwitchOverride: null,
            now,
            mutation.Actor,
            ct).ConfigureAwait(false);

         await db.SaveChangesAsync(ct).ConfigureAwait(false);
         AdvanceObservedDbVersionIfContiguous(prevStateVersion, newStateVersion);

         return await _cache.SetAsync(stamped, mutation, ct).ConfigureAwait(false);
      }
      finally
      {
         _writeGate.Release();
      }
   }

   /// <inheritdoc />
   public async ValueTask<bool> RemoveAsync(
      string flagKey,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(flagKey);
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      if (ShouldSkipDbWrite(mutation))
      {
         return await _cache.RemoveAsync(flagKey, mutation, ct).ConfigureAwait(false);
      }

      await _writeGate.WaitAsync(ct).ConfigureAwait(false);

      try
      {
         var now = _timeProvider.GetUtcNow();

         await using var lease = await RentContextAsync(ct).ConfigureAwait(false);
         var db = lease.Context;

         var existing = await db.Set<FlagRecordEntity>()
            .FirstOrDefaultAsync(x => x.Key == flagKey, ct)
            .ConfigureAwait(false);

         if (existing is null)
         {
            return await _cache.RemoveAsync(flagKey, mutation, ct).ConfigureAwait(false);
         }

         FlagEntityMapper.TryToDefinition(existing, out var previousFromDb);

         db.Set<FlagRecordEntity>().Remove(existing);

         var (prevStateVersion, newStateVersion) = await BumpStateVersionAsync(
            db,
            globalKillSwitchOverride: null,
            now,
            mutation.Actor,
            ct).ConfigureAwait(false);

         await db.SaveChangesAsync(ct).ConfigureAwait(false);
         AdvanceObservedDbVersionIfContiguous(prevStateVersion, newStateVersion);

         var removedFromCache = await _cache.RemoveAsync(flagKey, mutation, ct).ConfigureAwait(false);

         if (!removedFromCache)
         {
            var fallbackChange = new FlagChangeEvent
            {
               FlagKey = flagKey,
               Namespace = previousFromDb?.Namespace ?? existing.Namespace,
               Kind = FlagChangeKind.Deleted,
               Version = existing.Version + 1,
               Actor = mutation.Actor,
               Reason = mutation.Reason,
               Source = mutation.Source ?? "local",
               CorrelationId = mutation.CorrelationId,
               OccurredAtUtc = now,
               Previous = previousFromDb,
               Current = null,
               GlobalKillSwitchActive = _cache.GetSnapshot().GlobalKillSwitchActive
            };

            await _cache.PublishChangeAsync(fallbackChange, ct).ConfigureAwait(false);
         }

         return true;
      }
      finally
      {
         _writeGate.Release();
      }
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
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      if (ShouldSkipDbWrite(mutation))
      {
         return await _cache.SetKillSwitchAsync(flagKey, active, killSwitchValue, mutation, ct).ConfigureAwait(false);
      }

      await _writeGate.WaitAsync(ct).ConfigureAwait(false);

      try
      {
         var now = _timeProvider.GetUtcNow();

         await using var lease = await RentContextAsync(ct).ConfigureAwait(false);
         var db = lease.Context;

         var existing = await db.Set<FlagRecordEntity>()
            .FirstOrDefaultAsync(x => x.Key == flagKey, ct)
            .ConfigureAwait(false);

         if (existing is null || !FlagEntityMapper.TryToDefinition(existing, out var current) || current is null)
         {
            return null;
         }

         var updated = current
            .WithKillSwitch(active, killSwitchValue)
            .WithStamp(existing.Version + 1, now, mutation.Actor);

         FlagEntityMapper.ApplyToEntity(existing, updated);

         var (prevStateVersion, newStateVersion) = await BumpStateVersionAsync(
            db,
            globalKillSwitchOverride: null,
            now,
            mutation.Actor,
            ct).ConfigureAwait(false);

         await db.SaveChangesAsync(ct).ConfigureAwait(false);
         AdvanceObservedDbVersionIfContiguous(prevStateVersion, newStateVersion);

         _cache.SeedCacheSilently(current);

         return await _cache.SetKillSwitchAsync(flagKey, active, killSwitchValue, mutation, ct).ConfigureAwait(false);
      }
      finally
      {
         _writeGate.Release();
      }
   }

   /// <inheritdoc />
   public async ValueTask SetGlobalKillSwitchAsync(
      bool active,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      if (ShouldSkipDbWrite(mutation))
      {
         await _cache.SetGlobalKillSwitchAsync(active, mutation, ct).ConfigureAwait(false);
         return;
      }

      await _writeGate.WaitAsync(ct).ConfigureAwait(false);

      try
      {
         var now = _timeProvider.GetUtcNow();

         await using var lease = await RentContextAsync(ct).ConfigureAwait(false);
         var db = lease.Context;

         var (prevStateVersion, newStateVersion) = await BumpStateVersionAsync(
            db,
            globalKillSwitchOverride: active,
            now,
            mutation.Actor,
            ct).ConfigureAwait(false);

         await db.SaveChangesAsync(ct).ConfigureAwait(false);
         AdvanceObservedDbVersionIfContiguous(prevStateVersion, newStateVersion);

         await _cache.SetGlobalKillSwitchAsync(active, mutation, ct).ConfigureAwait(false);
      }
      finally
      {
         _writeGate.Release();
      }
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
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      if (ShouldSkipDbWrite(mutation))
      {
         return await _cache.SetPercentageRolloutAsync(flagKey, percentage, bucketAttribute, mutation, ct).ConfigureAwait(false);
      }

      await _writeGate.WaitAsync(ct).ConfigureAwait(false);

      try
      {
         var now = _timeProvider.GetUtcNow();

         await using var lease = await RentContextAsync(ct).ConfigureAwait(false);
         var db = lease.Context;

         var existing = await db.Set<FlagRecordEntity>()
            .FirstOrDefaultAsync(x => x.Key == flagKey, ct)
            .ConfigureAwait(false);

         if (existing is null || !FlagEntityMapper.TryToDefinition(existing, out var current) || current is null)
         {
            return null;
         }

         var updated = current
            .WithRolloutPercentage(percentage, bucketAttribute)
            .WithStamp(existing.Version + 1, now, mutation.Actor);

         FlagEntityMapper.ApplyToEntity(existing, updated);

         var (prevStateVersion, newStateVersion) = await BumpStateVersionAsync(
            db,
            globalKillSwitchOverride: null,
            now,
            mutation.Actor,
            ct).ConfigureAwait(false);

         await db.SaveChangesAsync(ct).ConfigureAwait(false);
         AdvanceObservedDbVersionIfContiguous(prevStateVersion, newStateVersion);

         _cache.SeedCacheSilently(current);

         return await _cache.SetPercentageRolloutAsync(flagKey, percentage, bucketAttribute, mutation, ct).ConfigureAwait(false);
      }
      finally
      {
         _writeGate.Release();
      }
   }

   /// <inheritdoc />
   public async ValueTask ReplaceAllAsync(
      IEnumerable<FlagDefinition> definitions,
      bool? globalKillSwitchActive = null,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(definitions);
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      var list = definitions.Where(static d => d is not null && !string.IsNullOrWhiteSpace(d.Key)).ToList();

      if (ShouldSkipDbWrite(mutation))
      {
         await _cache.ReplaceAllAsync(list, globalKillSwitchActive, mutation, ct).ConfigureAwait(false);
         return;
      }

      await _writeGate.WaitAsync(ct).ConfigureAwait(false);

      try
      {
         var now = _timeProvider.GetUtcNow();

         await using var lease = await RentContextAsync(ct).ConfigureAwait(false);
         var db = lease.Context;

         var existingRows = await db.Set<FlagRecordEntity>().ToListAsync(ct).ConfigureAwait(false);
         var incomingByKey = new Dictionary<string, FlagDefinition>(list.Count, StringComparer.Ordinal);

         for (var i = 0; i < list.Count; i++)
         {
            incomingByKey[list[i].Key] = list[i].WithStamp(Math.Max(1L, list[i].Version), now, mutation.Actor ?? list[i].UpdatedBy);
         }

         var existingByKey = new Dictionary<string, FlagRecordEntity>(existingRows.Count, StringComparer.Ordinal);

         for (var i = 0; i < existingRows.Count; i++)
         {
            existingByKey[existingRows[i].Key] = existingRows[i];

            if (!incomingByKey.ContainsKey(existingRows[i].Key))
            {
               db.Set<FlagRecordEntity>().Remove(existingRows[i]);
            }
         }

         foreach (var pair in incomingByKey)
         {
            if (existingByKey.TryGetValue(pair.Key, out var row))
            {
               var bumped = pair.Value.WithStamp(Math.Max(row.Version + 1, pair.Value.Version), now, mutation.Actor ?? pair.Value.UpdatedBy);
               FlagEntityMapper.ApplyToEntity(row, bumped);
               incomingByKey[pair.Key] = bumped;
            }
            else
            {
               db.Set<FlagRecordEntity>().Add(FlagEntityMapper.ToEntity(pair.Value));
            }
         }

         var (prevStateVersion, newStateVersion) = await BumpStateVersionAsync(
            db,
            globalKillSwitchActive,
            now,
            mutation.Actor,
            ct).ConfigureAwait(false);

         await db.SaveChangesAsync(ct).ConfigureAwait(false);

         if (globalKillSwitchActive.HasValue)
         {
            Volatile.Write(ref _lastObservedDbVersion, newStateVersion);
         }
         else
         {
            AdvanceObservedDbVersionIfContiguous(prevStateVersion, newStateVersion);
         }

         await _cache.ReplaceAllAsync(incomingByKey.Values, globalKillSwitchActive, mutation, ct).ConfigureAwait(false);
      }
      finally
      {
         _writeGate.Release();
      }
   }

   /// <inheritdoc />
   public void Dispose()
      => DisposeAsync().AsTask().GetAwaiter().GetResult();

   /// <inheritdoc />
   public async ValueTask DisposeAsync()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      if (_pollCts is not null)
      {
         await _pollCts.CancelAsync().ConfigureAwait(false);
      }

      if (_pollTask is not null)
      {
         try
         {
            await _pollTask.ConfigureAwait(false);
         }
         catch (OperationCanceledException)
         {
         }
      }

      _pollCts?.Dispose();
      _writeGate.Dispose();
   }

   private bool ShouldSkipDbWrite(FlagMutationContext mutation)
      => !_options.PersistRemoteMqttUpdates
         && mutation.Source is not null
         && mutation.Source.StartsWith("mqtt:", StringComparison.Ordinal);

   private async ValueTask<DbContextLease<TContext>> RentContextAsync(CancellationToken ct)
   {
      if (_contextFactory is not null)
      {
         var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
         return new DbContextLease<TContext>(context, scope: null, ownsContext: true);
      }

      var scope = _scopeFactory!.CreateAsyncScope();
      var scopedContext = scope.ServiceProvider.GetRequiredService<TContext>();

      return new DbContextLease<TContext>(scopedContext, scope, ownsContext: false);
   }

   private void AdvanceObservedDbVersionIfContiguous(long previousDbVersion, long newDbVersion)
   {
      if (Volatile.Read(ref _lastObservedDbVersion) == previousDbVersion)
      {
         Volatile.Write(ref _lastObservedDbVersion, newDbVersion);
      }
   }

   private static async ValueTask<(long PreviousStateVersion, long NewStateVersion)> BumpStateVersionAsync(
      TContext db,
      bool? globalKillSwitchOverride,
      DateTimeOffset now,
      string? actor,
      CancellationToken ct)
   {
      var state = await db.Set<FlagSystemStateEntity>()
         .FirstOrDefaultAsync(static x => x.Id == FlagSystemStateEntity.DefaultRowId, ct)
         .ConfigureAwait(false);

      if (state is null)
      {
         state = new FlagSystemStateEntity
         {
            Id = FlagSystemStateEntity.DefaultRowId,
            GlobalKillSwitchActive = globalKillSwitchOverride ?? false,
            StateVersion = 1,
            UpdatedAtUtc = now,
            UpdatedBy = actor
         };

         db.Set<FlagSystemStateEntity>().Add(state);
         return (0L, state.StateVersion);
      }

      var previousVersion = state.StateVersion;

      if (globalKillSwitchOverride.HasValue)
      {
         state.GlobalKillSwitchActive = globalKillSwitchOverride.Value;
      }

      state.StateVersion++;
      state.UpdatedAtUtc = now;
      state.UpdatedBy = actor;

      return (previousVersion, state.StateVersion);
   }

   private async Task RunPollingLoopAsync(TimeSpan interval, CancellationToken ct)
   {
      using var timer = new PeriodicTimer(interval);

      while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
      {
         try
         {
            await RefreshFromDatabaseAsync(force: false, ct).ConfigureAwait(false);
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            break;
         }
         catch
         {
         }
      }
   }
}
