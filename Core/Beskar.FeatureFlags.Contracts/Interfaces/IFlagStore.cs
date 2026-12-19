using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Interfaces;

/// <summary>
/// Read-only provider exposing lock-free immutable flag snapshots.
/// </summary>
public interface IFlagStore
{
   /// <summary>Logical name identifying this store implementation.</summary>
   public string Name { get; }

   /// <summary>Returns the current lock-free immutable snapshot.</summary>
   public FlagSnapshot GetSnapshot();

   /// <summary>Attempts to retrieve a flag definition by key.</summary>
   public bool TryGet(string flagKey, out FlagDefinition? definition);
}
