using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Tests.Fixtures;

public sealed class TestEnvironmentEnricher : IFlagContextEnricher
{
   public FlagContext Enrich(FlagContext context)
      => context.WithAttribute("enrichedEnv", "staging");
}
