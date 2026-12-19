namespace Beskar.FeatureFlags.Contracts.Interfaces;

/// <summary>
/// Mutable flag store supporting runtime registration and removal of <see cref="IFlagChangeObserver"/> instances.
/// </summary>
public interface IObservableFlagStore : IMutableFlagStore
{
   /// <summary>Registers an observer invoked after every store mutation.</summary>
   public void AddObserver(IFlagChangeObserver observer);

   /// <summary>Removes a previously registered observer.</summary>
   public void RemoveObserver(IFlagChangeObserver observer);
}
