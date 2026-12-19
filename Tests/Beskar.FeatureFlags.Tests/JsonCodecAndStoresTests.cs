using System.Text;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Observability;
using Beskar.FeatureFlags.Serialization;
using Beskar.FeatureFlags.Stores;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Tests;

public sealed class JsonCodecAndStoresTests
{
   [Test]
   public async Task JsonCodecRoundTripsAllValueKindsAndRejectsMalformedPayloads()
   {
      FlagValue[] values =
      [
         FlagValue.True,
         FlagValue.FromInt32(123),
         FlagValue.FromInt64(9_876_543_210L),
         FlagValue.FromDouble(3.75d),
         FlagValue.FromDecimal(123.4567m),
         FlagValue.FromString("hello"),
         FlagValue.FromTimeSpan(TimeSpan.FromSeconds(90)),
         FlagValue.FromDateTimeOffset(new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero)),
         FlagValue.FromJson("{\"a\":1,\"b\":[true]}")
      ];

      for (var i = 0; i < values.Length; i++)
      {
         var def = FlagDefinition.CreateValue($"flag.{i}", values[i]);
         var bytes = FlagJsonCodec.SerializeDefinition(def);
         var ok = FlagJsonCodec.TryDeserializeDefinition(bytes, out var roundTripped);

         await Assert.That(ok).IsTrue();
         await Assert.That(roundTripped).IsNotNull();
         await Assert.That(roundTripped!.FallthroughValue).IsEqualTo(values[i]);
      }

      await Assert.That(FlagJsonCodec.TryDeserializeDefinition(Encoding.UTF8.GetBytes("{bad"), out _)).IsFalse();
      await Assert.That(FlagJsonCodec.TryDeserializeDefinition([], out _)).IsFalse();
   }

   [Test]
   public async Task JsonFileStoreCompositeStoreEnvStoreAndDiWorkEndToEnd()
   {
      var tempDir = Path.Combine(Path.GetTempPath(), $"beskar-ff-core-{Guid.NewGuid():N}");
      var filePath = Path.Combine(tempDir, "flags.json");
      var envPrefix = $"BESKAR_FF_TEST_{Guid.NewGuid():N}_";

      try
      {
         Environment.SetEnvironmentVariable($"{envPrefix}API__RATE", "0.25");
         Environment.SetEnvironmentVariable($"{envPrefix}API__TIMEOUT", "00:00:15");
         Environment.SetEnvironmentVariable($"{envPrefix}API__PAYLOAD", "{\"ok\":true}");
         Environment.SetEnvironmentVariable($"{envPrefix}API__CUTOVER", "2027-01-01T00:00:00Z");

         var services = new ServiceCollection();
         services.AddBeskarFeatureFlags()
            .UseJsonFileStore(filePath, o => o.WatchForExternalChanges = false)
            .UseEnvironmentOverrides(envPrefix);

         await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

         var store = provider.GetRequiredService<IMutableFlagStore>();
         var evaluator = provider.GetRequiredService<IFlagEvaluator>();

         await store.SetAsync(FlagDefinition.CreateValue("api.rate", FlagValue.FromDecimal(0.99m)));
         await store.SetAsync(FlagDefinition.CreateBoolean("api.local-only", true));

         await Assert.That(evaluator.EvaluateDecimal("api.rate").Value).IsEqualTo(0.25m);
         await Assert.That(evaluator.EvaluateTimeSpan("api.timeout").Value).IsEqualTo(TimeSpan.FromSeconds(15));
         await Assert.That(evaluator.EvaluateJson("api.payload").Value).IsEqualTo("{\"ok\":true}");
         await Assert.That(evaluator.EvaluateDateTimeOffset("api.cutover").Value).IsEqualTo(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
         await Assert.That(evaluator.EvaluateBool("api.local-only").Value).IsTrue();

         using var reopened = new JsonFileFlagStore(new JsonFileFlagStoreOptions { FilePath = filePath, WatchForExternalChanges = false });
         await Assert.That(reopened.TryGet("api.local-only", out _)).IsTrue();
      }
      finally
      {
         Environment.SetEnvironmentVariable($"{envPrefix}API__RATE", null);
         Environment.SetEnvironmentVariable($"{envPrefix}API__TIMEOUT", null);
         Environment.SetEnvironmentVariable($"{envPrefix}API__PAYLOAD", null);
         Environment.SetEnvironmentVariable($"{envPrefix}API__CUTOVER", null);

         if (Directory.Exists(tempDir))
         {
            Directory.Delete(tempDir, recursive: true);
         }
      }
   }

   [Test]
   [Timeout(5000)]
   public async Task ChangeHubStreamsFilteredChangesDeterministically(CancellationToken ct)
   {
      var hub = new FlagChangeHub();
      var store = new InMemoryFlagStore(observers: [hub]);
      var received = new List<FlagChangeEvent>();
      var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var watch = Task.Run(async () =>
      {
         started.TrySetResult();

         await foreach (var evt in hub.WatchAsync("billing.v2", ct))
         {
            received.Add(evt);

            if (received.Count == 2)
            {
               break;
            }
         }
      }, ct);

      await started.Task;

      while (hub.SubscriberCount == 0)
      {
         await Task.Yield();
      }

      await store.SetAsync(FlagDefinition.CreateBoolean("ignored.flag", true), ct: ct);
      await store.SetAsync(FlagDefinition.CreateBoolean("billing.v2", true), FlagMutationContext.By("alice"), ct);
      await store.SetKillSwitchAsync("billing.v2", true, FlagValue.False, FlagMutationContext.By("sre"), ct);

      await watch;

      await Assert.That(received.Count).IsEqualTo(2);
      await Assert.That(received[0].Kind).IsEqualTo(FlagChangeKind.Created);
      await Assert.That(received[1].Kind).IsEqualTo(FlagChangeKind.KillSwitchToggled);
   }
}
