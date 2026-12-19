using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.DependencyInjection;
using Beskar.Audit.Sinks.DependencyInjection;
using Beskar.Audit.Sinks.Memory;
using Beskar.FeatureFlags.Audit.Observers;
using Beskar.FeatureFlags.Audit.Options;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Audit.Tests.Fixtures;

internal sealed class AuditObserverHarness : IAsyncDisposable
{
   private readonly ServiceProvider _provider;

   private AuditObserverHarness(
      ServiceProvider provider,
      AuditingFlagChangeObserver observer,
      InMemoryAuditSink sink)
   {
      _provider = provider;
      Observer = observer;
      Sink = sink;
   }

   public AuditingFlagChangeObserver Observer { get; }

   public InMemoryAuditSink Sink { get; }

   public static AuditObserverHarness Create(FlagAuditOptions? options = null)
   {
      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();

      var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
      var recorder = provider.GetRequiredService<IAuditRecorder>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();
      var observer = new AuditingFlagChangeObserver(recorder, options);

      return new AuditObserverHarness(provider, observer, sink);
   }

   public ValueTask DisposeAsync()
      => _provider.DisposeAsync();
}
