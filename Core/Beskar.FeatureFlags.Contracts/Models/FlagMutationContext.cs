namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Provenance metadata describing who initiated a flag mutation, why it happened, and which node/transport originated it.
/// </summary>
public readonly record struct FlagMutationContext(
   string? Actor = null,
   string? Reason = null,
   string? Source = null,
   string? CorrelationId = null)
{
   /// <summary>Default anonymous local mutation context.</summary>
   public static FlagMutationContext Local => new(Source: "local");

   /// <summary>Creates a mutation context attributed to a specific actor and reason.</summary>
   public static FlagMutationContext By(string actor, string? reason = null, string? source = "local")
      => new(Actor: actor, Reason: reason, Source: source);
}
