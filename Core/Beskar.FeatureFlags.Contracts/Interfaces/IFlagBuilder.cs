using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Contracts.Interfaces;

/// <summary>
/// Fluent builder for configuring <c>Beskar.FeatureFlags</c> stores, bucketers, flag sets, adapters, and observers.
/// </summary>
public interface IFlagBuilder
{
   /// <summary>Underlying service collection being configured.</summary>
   public IServiceCollection Services { get; }
}
