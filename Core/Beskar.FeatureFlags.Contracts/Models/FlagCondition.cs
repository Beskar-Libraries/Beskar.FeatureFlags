using Beskar.FeatureFlags.Contracts.Enums;

namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Single targeting predicate evaluated against a <see cref="FlagContext"/> attribute.
/// </summary>
public sealed class FlagCondition
{
   /// <summary>Context attribute name to inspect (for example, <c>tenantId</c>, <c>region</c>, or <c>plan</c>).</summary>
   public required string Attribute { get; init; }

   /// <summary>Comparison operator applied to the attribute.</summary>
   public required FlagRuleOperator Operator { get; init; }

   /// <summary>Single comparison operand for scalar operators.</summary>
   public string? Value { get; init; }

   /// <summary>Set of comparison operands for <see cref="FlagRuleOperator.In"/> and <see cref="FlagRuleOperator.NotIn"/>.</summary>
   public IReadOnlyList<string>? Values { get; init; }

   /// <summary>Whether string comparisons are case-sensitive (defaults to case-insensitive).</summary>
   public bool CaseSensitive { get; init; }

   /// <summary>Creates an equality condition.</summary>
   public static FlagCondition Equal(string attribute, string value, bool caseSensitive = false)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.Equals,
         Value = value,
         CaseSensitive = caseSensitive
      };

   /// <summary>Creates an inequality condition.</summary>
   public static FlagCondition NotEqual(string attribute, string value, bool caseSensitive = false)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.NotEquals,
         Value = value,
         CaseSensitive = caseSensitive
      };

   /// <summary>Creates a set-membership condition.</summary>
   public static FlagCondition InSet(string attribute, IReadOnlyList<string> values, bool caseSensitive = false)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.In,
         Values = values,
         CaseSensitive = caseSensitive
      };

   /// <summary>Creates a set-exclusion condition.</summary>
   public static FlagCondition NotInSet(string attribute, IReadOnlyList<string> values, bool caseSensitive = false)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.NotIn,
         Values = values,
         CaseSensitive = caseSensitive
      };

   /// <summary>Creates a prefix match condition.</summary>
   public static FlagCondition StartsWith(string attribute, string prefix, bool caseSensitive = false)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.StartsWith,
         Value = prefix,
         CaseSensitive = caseSensitive
      };

   /// <summary>Creates a suffix match condition.</summary>
   public static FlagCondition EndsWith(string attribute, string suffix, bool caseSensitive = false)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.EndsWith,
         Value = suffix,
         CaseSensitive = caseSensitive
      };

   /// <summary>Creates a substring containment condition.</summary>
   public static FlagCondition Contains(string attribute, string substring, bool caseSensitive = false)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.Contains,
         Value = substring,
         CaseSensitive = caseSensitive
      };

   /// <summary>Creates a numeric strictly-greater-than condition.</summary>
   public static FlagCondition GreaterThan(string attribute, string threshold)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.GreaterThan,
         Value = threshold
      };

   /// <summary>Creates a numeric greater-than-or-equal condition.</summary>
   public static FlagCondition GreaterThanOrEqual(string attribute, string threshold)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.GreaterThanOrEqual,
         Value = threshold
      };

   /// <summary>Creates a numeric strictly-less-than condition.</summary>
   public static FlagCondition LessThan(string attribute, string threshold)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.LessThan,
         Value = threshold
      };

   /// <summary>Creates a numeric less-than-or-equal condition.</summary>
   public static FlagCondition LessThanOrEqual(string attribute, string threshold)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.LessThanOrEqual,
         Value = threshold
      };

   /// <summary>Creates a semantic-version minimum condition.</summary>
   public static FlagCondition SemVerAtLeast(string attribute, string minVersion)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.SemVerAtLeast,
         Value = minVersion
      };

   /// <summary>Creates a semantic-version upper-bound condition.</summary>
   public static FlagCondition SemVerBelow(string attribute, string maxVersionExclusive)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.SemVerBelow,
         Value = maxVersionExclusive
      };

   /// <summary>Creates an attribute-presence condition.</summary>
   public static FlagCondition Exists(string attribute)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.Exists
      };

   /// <summary>Creates an attribute-absence condition.</summary>
   public static FlagCondition NotExists(string attribute)
      => new()
      {
         Attribute = attribute,
         Operator = FlagRuleOperator.NotExists
      };
}
