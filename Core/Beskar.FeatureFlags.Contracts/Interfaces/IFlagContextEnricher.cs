using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Interfaces;

/// <summary>
/// Pluggable enricher augmenting a <see cref="FlagContext"/> with default or ambient attributes before evaluation.
/// </summary>
public interface IFlagContextEnricher
{
   /// <summary>Returns an enriched evaluation context.</summary>
   public FlagContext Enrich(FlagContext context);
}
