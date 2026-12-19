using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Observability;

/// <summary>
/// Lock-free broadcast hub streaming live <see cref="FlagChangeEvent"/> notifications to reactive consumers.
/// </summary>
public sealed class FlagChangeHub : IFlagChangeStream, IFlagChangeObserver
{
   private readonly ConcurrentDictionary<long, Channel<FlagChangeEvent>> _subscribers = new();
   private long _nextSubscriberId;

   /// <summary>Current number of active stream subscribers.</summary>
   public int SubscriberCount => _subscribers.Count;

   /// <inheritdoc />
   public ValueTask OnFlagChangedAsync(FlagChangeEvent change, CancellationToken ct = default)
   {
      foreach (var pair in _subscribers)
      {
         pair.Value.Writer.TryWrite(change);
      }

      return ValueTask.CompletedTask;
   }

   /// <inheritdoc />
   public async IAsyncEnumerable<FlagChangeEvent> WatchAsync(
      string? flagKeyFilter = null,
      [EnumeratorCancellation] CancellationToken ct = default)
   {
      var id = Interlocked.Increment(ref _nextSubscriberId);
      var channel = Channel.CreateBounded<FlagChangeEvent>(new BoundedChannelOptions(256)
      {
         FullMode = BoundedChannelFullMode.DropOldest,
         SingleReader = true,
         SingleWriter = false
      });

      _subscribers[id] = channel;

      try
      {
         await foreach (var change in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
         {
            if (flagKeyFilter is null
               || string.Equals(change.FlagKey, flagKeyFilter, StringComparison.Ordinal)
               || string.Equals(change.FlagKey, "*", StringComparison.Ordinal))
            {
               yield return change;
            }
         }
      }
      finally
      {
         _subscribers.TryRemove(id, out _);
         channel.Writer.TryComplete();
      }
   }
}
