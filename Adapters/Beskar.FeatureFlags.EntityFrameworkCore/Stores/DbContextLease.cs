using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Stores;

internal readonly struct DbContextLease<TContext>(
   TContext context,
   AsyncServiceScope? scope,
   bool ownsContext)
   : IAsyncDisposable
   where TContext : DbContext
{
   private readonly AsyncServiceScope? _scope = scope;
   private readonly bool _ownsContext = ownsContext;

   public TContext Context { get; } = context;

   public async ValueTask DisposeAsync()
   {
      if (_scope.HasValue)
      {
         await _scope.Value.DisposeAsync().ConfigureAwait(false);
         return;
      }

      if (_ownsContext)
      {
         await Context.DisposeAsync().ConfigureAwait(false);
      }
   }
}
