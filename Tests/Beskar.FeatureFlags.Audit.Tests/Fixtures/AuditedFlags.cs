using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Audit.Tests.Fixtures;

[FlagSet(Prefix = "audit", Namespace = "sec")]
public sealed partial class AuditedFlags
{
   [FeatureFlag("mfa-required", DefaultValue = false)]
   public partial bool IsMfaRequired(FlagContext? context = null);
}
