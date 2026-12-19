namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Weighted multivariate experiment or rollout bucket measured in basis points (0..10000 where 10000 = 100.00%).
/// </summary>
public sealed class FlagVariantWeight
{
   /// <summary>Logical identifier of this variant (for example, <c>control</c> or <c>treatment-b</c>).</summary>
   public required string VariantKey { get; init; }

   /// <summary>Value served when a subject falls into this variant bucket.</summary>
   public required FlagValue Value { get; init; }

   /// <summary>Allocation weight in basis points (0 to 10000, where 100 = 1%).</summary>
   public required int WeightBasisPoints { get; init; }
}
