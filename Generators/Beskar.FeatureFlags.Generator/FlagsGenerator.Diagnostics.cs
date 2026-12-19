using Microsoft.CodeAnalysis;

namespace Beskar.FeatureFlags.Generator;

public sealed partial class FlagsGenerator
{
   private const string DiagnosticsCategory = "Beskar.FeatureFlags";

   internal static readonly DiagnosticDescriptor MustBePartialRule = new(
      id: "BF0001",
      title: "Flag set container must be partial",
      messageFormat: "Type '{0}' decorated with [FlagSet] must be declared partial",
      category: DiagnosticsCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   internal static readonly DiagnosticDescriptor DuplicateFlagKeyRule = new(
      id: "BF0002",
      title: "Duplicate flag key",
      messageFormat: "Flag key '{0}' is declared more than once in flag set '{1}'",
      category: DiagnosticsCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   internal static readonly DiagnosticDescriptor InvalidFlagKeyRule = new(
      id: "BF0003",
      title: "Invalid flag key",
      messageFormat: "Flag key '{0}' must be non-empty and contain only ASCII letters, digits, '.', '-', '_', ':', or '/'",
      category: DiagnosticsCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   internal static readonly DiagnosticDescriptor UnsupportedFlagTypeRule = new(
      id: "BF0004",
      title: "Unsupported flag return type",
      messageFormat: "Method '{0}' uses unsupported flag type '{1}'. Supported types are bool, int, long, double, decimal, string, TimeSpan, DateTimeOffset, and enum types.",
      category: DiagnosticsCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   internal static readonly DiagnosticDescriptor InvalidDefaultValueRule = new(
      id: "BF0005",
      title: "Incompatible default flag value",
      messageFormat: "DefaultValue on flag method '{0}' is not compatible with return type '{1}'",
      category: DiagnosticsCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   internal static readonly DiagnosticDescriptor InvalidMethodSignatureRule = new(
      id: "BF0006",
      title: "Invalid flag method signature",
      messageFormat: "Flag method '{0}' must be a non-static, non-generic partial method accepting either no parameters or a single FlagContext parameter",
      category: DiagnosticsCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   internal static readonly DiagnosticDescriptor InvalidBoundsRule = new(
      id: "BF0007",
      title: "Invalid live config bounds",
      messageFormat: "LiveConfig method '{0}' has MinValue ({1}) greater than MaxValue ({2})",
      category: DiagnosticsCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   internal static readonly DiagnosticDescriptor ConflictingAttributesRule = new(
      id: "BF0008",
      title: "Conflicting flag attributes",
      messageFormat: "Method '{0}' cannot declare both [FeatureFlag] and [LiveConfig]",
      category: DiagnosticsCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   internal static readonly DiagnosticDescriptor EnclosingTypeMustBePartialRule = new(
      id: "BF0009",
      title: "Enclosing type of nested flag set must be partial",
      messageFormat: "Enclosing type '{0}' of nested [FlagSet] '{1}' must be declared partial",
      category: DiagnosticsCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   private static readonly Dictionary<string, DiagnosticDescriptor> DiagnosticsMap = new(StringComparer.Ordinal)
   {
      [MustBePartialRule.Id] = MustBePartialRule,
      [DuplicateFlagKeyRule.Id] = DuplicateFlagKeyRule,
      [InvalidFlagKeyRule.Id] = InvalidFlagKeyRule,
      [UnsupportedFlagTypeRule.Id] = UnsupportedFlagTypeRule,
      [InvalidDefaultValueRule.Id] = InvalidDefaultValueRule,
      [InvalidMethodSignatureRule.Id] = InvalidMethodSignatureRule,
      [InvalidBoundsRule.Id] = InvalidBoundsRule,
      [ConflictingAttributesRule.Id] = ConflictingAttributesRule,
      [EnclosingTypeMustBePartialRule.Id] = EnclosingTypeMustBePartialRule
   };
}
