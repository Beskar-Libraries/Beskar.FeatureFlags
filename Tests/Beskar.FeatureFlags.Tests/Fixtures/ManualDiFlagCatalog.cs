using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Tests.Fixtures;

public sealed class ManualDiFlagCatalog : IFlagCatalog
{
   public static ManualDiFlagCatalog Instance { get; } = new();

   public string Namespace => "di";

   public IReadOnlyList<FlagDescriptor> Descriptors { get; } =
   [
      new FlagDescriptor
      {
         Key = "di.enabled",
         Namespace = "di",
         ValueKind = FlagValueKind.Boolean,
         DefaultValue = FlagValue.False,
         IsLiveConfig = false,
         Description = "Manual DI test flag"
      }
   ];

   public async ValueTask SeedMissingDefaultsAsync(
      IMutableFlagStore store,
      CancellationToken ct = default)
   {
      if (store.TryGet("di.enabled", out _))
      {
         return;
      }

      await store.SetAsync(Descriptors[0].ToDefaultDefinition(), FlagMutationContext.By("init"), ct).ConfigureAwait(false);
   }
}
