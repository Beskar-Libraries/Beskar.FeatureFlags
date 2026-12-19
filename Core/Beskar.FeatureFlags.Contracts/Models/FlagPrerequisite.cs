namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Dependency requiring another flag to evaluate to an expected value before the dependent flag can activate.
/// </summary>
public sealed class FlagPrerequisite
{
   /// <summary>Key of the prerequisite flag to evaluate.</summary>
   public required string FlagKey { get; init; }

   /// <summary>Required value the prerequisite flag must produce.</summary>
   public required FlagValue ExpectedValue { get; init; }
}
