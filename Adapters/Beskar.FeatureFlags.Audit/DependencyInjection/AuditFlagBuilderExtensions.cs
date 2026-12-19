using Beskar.Audit.Contracts.Interfaces;
using Beskar.FeatureFlags.Audit.Observers;
using Beskar.FeatureFlags.Audit.Options;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.FeatureFlags.Audit.DependencyInjection;

/// <summary>
/// Fluent <see cref="IFlagBuilder"/> extensions enabling automatic <c>Beskar.Audit</c> logging of flag changes.
/// </summary>
public static class AuditFlagBuilderExtensions
{
   extension(IFlagBuilder builder)
   {
      /// <summary>Automatically logs every flag mutation, rollout update, and kill-switch toggle to <see cref="IAuditRecorder"/>.</summary>
      public IFlagBuilder UseBeskarAudit(Action<FlagAuditOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(builder);

         var options = new FlagAuditOptions();
         configure?.Invoke(options);

         builder.Services.AddSingleton(options);
         builder.Services.AddSingleton<IFlagChangeObserver>(sp => new AuditingFlagChangeObserver(
            sp.GetRequiredService<IAuditRecorder>(),
            options));

         return builder;
      }
   }
}
