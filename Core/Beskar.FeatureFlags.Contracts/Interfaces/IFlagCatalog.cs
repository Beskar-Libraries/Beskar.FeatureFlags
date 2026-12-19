using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Contracts.Interfaces;

/// <summary>
/// Compile-time catalog describing a source-generated <c>[FlagSet]</c> and seeding its default definitions.
/// </summary>
public interface IFlagCatalog
{
   /// <summary>Logical namespace of this catalog.</summary>
   public string Namespace { get; }

   /// <summary>Compile-time metadata descriptors for every flag in the set.</summary>
   public IReadOnlyList<FlagDescriptor> Descriptors { get; }

   /// <summary>Seeds missing default definitions into <paramref name="store"/> without overwriting existing entries.</summary>
   public ValueTask SeedMissingDefaultsAsync(IMutableFlagStore store, CancellationToken ct = default);
}
