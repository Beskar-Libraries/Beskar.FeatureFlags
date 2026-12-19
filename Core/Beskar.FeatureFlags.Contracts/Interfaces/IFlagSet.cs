namespace Beskar.FeatureFlags.Contracts.Interfaces;

/// <summary>
/// Source-generated contract implemented by every <c>[FlagSet]</c> type for reflection-free NativeAOT instantiation and catalog discovery.
/// </summary>
public interface IFlagSet<out TSelf>
   where TSelf : IFlagSet<TSelf>
{
   /// <summary>Compile-time catalog containing all flag descriptors in this flag set.</summary>
   public static abstract IFlagCatalog Catalog { get; }

   /// <summary>Creates a strongly-typed flag set bound to <paramref name="evaluator"/> without reflection.</summary>
   public static abstract TSelf Create(IFlagEvaluator evaluator);
}
