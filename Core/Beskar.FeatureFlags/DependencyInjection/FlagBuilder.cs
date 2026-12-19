using Beskar.FeatureFlags.Contracts.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.DependencyInjection;

/// <summary>
/// Default <see cref="IFlagBuilder"/> wrapping an <see cref="IServiceCollection"/>.
/// </summary>
public sealed class FlagBuilder : IFlagBuilder
{
   /// <summary>Initializes a new <see cref="FlagBuilder"/>.</summary>
   public FlagBuilder(IServiceCollection services)
   {
      ArgumentNullException.ThrowIfNull(services);
      Services = services;
   }

   /// <inheritdoc />
   public IServiceCollection Services { get; }
}
