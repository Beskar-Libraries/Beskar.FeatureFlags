namespace Beskar.FeatureFlags.Stores;

/// <summary>
/// Configuration options for <see cref="JsonFileFlagStore"/> single-binary local JSON persistence and hot reload.
/// </summary>
public sealed class JsonFileFlagStoreOptions
{
   /// <summary>Path to the JSON flag document on disk.</summary>
   public required string FilePath { get; set; }

   /// <summary>Whether to watch the file with <see cref="FileSystemWatcher"/> and automatically hot-reload external edits.</summary>
   public bool WatchForExternalChanges { get; set; } = true;

   /// <summary>Whether to automatically create the file and parent directory if absent on startup.</summary>
   public bool AutoCreateFile { get; set; } = true;

   /// <summary>Debounce window in milliseconds coalescing rapid file-system change events.</summary>
   public int DebounceMilliseconds { get; set; } = 75;
}
