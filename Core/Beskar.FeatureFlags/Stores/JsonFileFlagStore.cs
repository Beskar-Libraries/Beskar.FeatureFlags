using System.Security.Cryptography;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Serialization;

namespace Beskar.FeatureFlags.Stores;

/// <summary>
/// Single-binary JSON file flag store combining lock-free in-memory reads, atomic write-and-move persistence, and debounced hot reload.
/// </summary>
public sealed class JsonFileFlagStore : IObservableFlagStore, IDisposable
{
   private readonly JsonFileFlagStoreOptions _options;
   private readonly InMemoryFlagStore _inner;
   private readonly Lock _fileIoLock = new();
   private readonly FileSystemWatcher? _watcher;
   private readonly Timer? _debounceTimer;

   private readonly string _fullPath;
   private readonly string _fileName;

   private byte[]? _lastPersistedSha256;
   private int _suppressWatcherCount;
   private int _disposed;

   /// <summary>Initializes a new <see cref="JsonFileFlagStore"/> and loads existing flags from disk when present.</summary>
   public JsonFileFlagStore(
      JsonFileFlagStoreOptions options,
      IEnumerable<IFlagChangeObserver>? observers = null,
      TimeProvider? timeProvider = null,
      FlagMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(options);
      ArgumentException.ThrowIfNullOrWhiteSpace(options.FilePath);

      _options = options;
      _fullPath = Path.GetFullPath(options.FilePath);
      _fileName = Path.GetFileName(_fullPath);
      _inner = new InMemoryFlagStore(observers, timeProvider, metrics, name: $"json-file:{_fileName}");

      var directory = Path.GetDirectoryName(_fullPath);

      if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
      {
         Directory.CreateDirectory(directory);
      }

      if (File.Exists(_fullPath))
      {
         ReloadFromDiskInternalAsync(
               FlagMutationContext.By("file", "Initial file load", "file"),
               skipIfMatchingLastSelfWrite: false,
               CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();
      }
      else if (options.AutoCreateFile)
      {
         PersistCurrentSnapshot();
      }

      if (options.WatchForExternalChanges && !string.IsNullOrEmpty(directory))
      {
         _debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
         _watcher = new FileSystemWatcher(directory, _fileName)
         {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime | NotifyFilters.FileName,
            EnableRaisingEvents = true
         };

         _watcher.Changed += OnFileEvent;
         _watcher.Created += OnFileEvent;
         _watcher.Renamed += OnFileRenamed;
      }
   }

   /// <inheritdoc />
   public string Name => _inner.Name;

   /// <summary>Full resolved path to the backing JSON file.</summary>
   public string FilePath => _fullPath;

   /// <inheritdoc />
   public void AddObserver(IFlagChangeObserver observer)
      => _inner.AddObserver(observer);

   /// <inheritdoc />
   public void RemoveObserver(IFlagChangeObserver observer)
      => _inner.RemoveObserver(observer);

   /// <inheritdoc />
   public FlagSnapshot GetSnapshot()
      => _inner.GetSnapshot();

   /// <inheritdoc />
   public bool TryGet(string flagKey, out FlagDefinition? definition)
      => _inner.TryGet(flagKey, out definition);

   /// <summary>Explicitly reloads the JSON file from disk and swaps the in-memory snapshot atomically.</summary>
   public ValueTask<bool> ReloadFromDiskAsync(CancellationToken ct = default)
      => ReloadFromDiskInternalAsync(
         FlagMutationContext.By("file", "Explicit disk reload", "file"),
         skipIfMatchingLastSelfWrite: false,
         ct);

   /// <inheritdoc />
   public async ValueTask<FlagDefinition> SetAsync(
      FlagDefinition definition,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      var (updated, change) = _inner.CommitSet(definition, mutation);
      PersistCurrentSnapshot();
      await _inner.PublishChangeAsync(change, ct).ConfigureAwait(false);
      return updated;
   }

   /// <inheritdoc />
   public async ValueTask<bool> RemoveAsync(
      string flagKey,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      var (removed, change) = _inner.CommitRemove(flagKey, mutation);

      if (!removed || change is null)
      {
         return false;
      }

      PersistCurrentSnapshot();
      await _inner.PublishChangeAsync(change, ct).ConfigureAwait(false);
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
      var (updated, change) = _inner.CommitSetKillSwitch(flagKey, active, killSwitchValue, mutation);

      if (updated is null || change is null)
      {
         return null;
      }

      PersistCurrentSnapshot();
      await _inner.PublishChangeAsync(change, ct).ConfigureAwait(false);
      return updated;
   }

   /// <inheritdoc />
   public async ValueTask SetGlobalKillSwitchAsync(
      bool active,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      var change = _inner.CommitSetGlobalKillSwitch(active, mutation);
      PersistCurrentSnapshot();
      await _inner.PublishChangeAsync(change, ct).ConfigureAwait(false);
   }

   /// <inheritdoc />
   public async ValueTask<FlagDefinition?> SetPercentageRolloutAsync(
      string flagKey,
      double percentage,
      string? bucketAttribute = null,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      var (updated, change) = _inner.CommitSetPercentageRollout(flagKey, percentage, bucketAttribute, mutation);

      if (updated is null || change is null)
      {
         return null;
      }

      PersistCurrentSnapshot();
      await _inner.PublishChangeAsync(change, ct).ConfigureAwait(false);
      return updated;
   }

   /// <inheritdoc />
   public async ValueTask ReplaceAllAsync(
      IEnumerable<FlagDefinition> definitions,
      bool? globalKillSwitchActive = null,
      FlagMutationContext mutation = default,
      CancellationToken ct = default)
   {
      var change = _inner.CommitReplaceAll(definitions, globalKillSwitchActive, mutation);
      PersistCurrentSnapshot();
      await _inner.PublishChangeAsync(change, ct).ConfigureAwait(false);
   }

   /// <inheritdoc />
   public void Dispose()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      if (_watcher is not null)
      {
         _watcher.EnableRaisingEvents = false;
         _watcher.Changed -= OnFileEvent;
         _watcher.Created -= OnFileEvent;
         _watcher.Renamed -= OnFileRenamed;
         _watcher.Dispose();
      }

      _debounceTimer?.Dispose();
   }

   private void PersistCurrentSnapshot()
   {
      var tempPath = _fullPath + ".tmp";

      lock (_fileIoLock)
      {
         var bytes = FlagJsonCodec.SerializeSnapshot(_inner.GetSnapshot(), indented: true);
         Interlocked.Increment(ref _suppressWatcherCount);

         try
         {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, _fullPath, overwrite: true);
            _lastPersistedSha256 = SHA256.HashData(bytes);
         }
         finally
         {
            Interlocked.Decrement(ref _suppressWatcherCount);
         }
      }
   }

   private async ValueTask<bool> ReloadFromDiskInternalAsync(
      FlagMutationContext mutation,
      bool skipIfMatchingLastSelfWrite,
      CancellationToken ct)
   {
      byte[]? bytes = null;
      var totalRead = 0;

      lock (_fileIoLock)
      {
         if (!File.Exists(_fullPath))
         {
            return false;
         }

         for (var attempt = 0; attempt < 3; attempt++)
         {
            try
            {
               using var stream = new FileStream(_fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
               bytes = new byte[stream.Length];
               totalRead = 0;

               while (totalRead < bytes.Length)
               {
                  var read = stream.Read(bytes, totalRead, bytes.Length - totalRead);

                  if (read == 0)
                  {
                     break;
                  }

                  totalRead += read;
               }

               break;
            }
            catch (IOException) when (attempt < 2)
            {
               Thread.Sleep(15);
            }
         }

         if (bytes is null || totalRead == 0)
         {
            return false;
         }

         if (skipIfMatchingLastSelfWrite && _lastPersistedSha256 is not null)
         {
            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(bytes.AsSpan(0, totalRead), digest);

            if (CryptographicOperations.FixedTimeEquals(digest, _lastPersistedSha256))
            {
               return false;
            }
         }
      }

      if (!FlagJsonCodec.TryDeserializeSnapshotDocument(bytes.AsSpan(0, totalRead), out var globalKill, out var definitions))
      {
         return false;
      }

      await _inner.ReplaceAllAsync(definitions, globalKill, mutation, ct).ConfigureAwait(false);
      return true;
   }

   private void OnFileEvent(object sender, FileSystemEventArgs e)
   {
      if (Volatile.Read(ref _suppressWatcherCount) > 0 || Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      _debounceTimer?.Change(Math.Max(10, _options.DebounceMilliseconds), Timeout.Infinite);
   }

   private void OnFileRenamed(object sender, RenamedEventArgs e)
   {
      if (!string.Equals(e.Name, _fileName, StringComparison.OrdinalIgnoreCase))
      {
         return;
      }

      OnFileEvent(sender, e);
   }

   private void OnDebounceElapsed(object? state)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      _ = ReloadFromWatcherSafelyAsync();
   }

   private async Task ReloadFromWatcherSafelyAsync()
   {
      try
      {
         await ReloadFromDiskInternalAsync(
            FlagMutationContext.By("file-watcher", "Hot-reloaded external JSON file change", "file"),
            skipIfMatchingLastSelfWrite: true,
            CancellationToken.None).ConfigureAwait(false);
      }
      catch
      {
      }
   }
}
