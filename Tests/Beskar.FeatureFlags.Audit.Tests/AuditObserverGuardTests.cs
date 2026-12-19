using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.DependencyInjection;
using Beskar.Audit.Sinks.DependencyInjection;
using Beskar.Audit.Sinks.Memory;
using Beskar.FeatureFlags.Audit.Observers;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Audit.Tests;

public sealed class AuditObserverGuardTests
{
   [Test]
   public async Task GuardsNullArgumentsAndDefaultsAnonymousActorToSystem()
   {
      await Assert.That(() => new AuditingFlagChangeObserver(null!)).Throws<ArgumentNullException>();

      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();

      await using var provider = services.BuildServiceProvider();
      var recorder = provider.GetRequiredService<IAuditRecorder>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();
      var observer = new AuditingFlagChangeObserver(recorder);

      await Assert.That(async () => await observer.OnFlagChangedAsync(null!)).Throws<ArgumentNullException>();

      await observer.OnFlagChangedAsync(new FlagChangeEvent
      {
         FlagKey = "anon.flag",
         Namespace = "default",
         Kind = FlagChangeKind.Created,
         Version = 1,
         Actor = null,
         OccurredAtUtc = DateTimeOffset.UtcNow
      });

      var records = sink.Snapshot();
      await Assert.That(records.Count).IsEqualTo(1);
      await Assert.That(records[0].ActorId).IsEqualTo("system");
   }
}
