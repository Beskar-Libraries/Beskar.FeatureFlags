using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.FeatureFlags.Contracts.Enums;

/// <summary>
/// Comparison operator used by targeting rule conditions.
/// </summary>
[FastEnum]
public enum FlagRuleOperator : byte
{
   /// <summary>Attribute value equals the target value.</summary>
   Equals = 0,

   /// <summary>Attribute value does not equal the target value.</summary>
   NotEquals = 1,

   /// <summary>Attribute value matches any item in the target set.</summary>
   In = 2,

   /// <summary>Attribute value matches none of the items in the target set.</summary>
   NotIn = 3,

   /// <summary>Attribute value starts with the target prefix.</summary>
   StartsWith = 4,

   /// <summary>Attribute value ends with the target suffix.</summary>
   EndsWith = 5,

   /// <summary>Attribute value contains the target substring.</summary>
   Contains = 6,

   /// <summary>Numeric attribute value is strictly greater than the target.</summary>
   GreaterThan = 7,

   /// <summary>Numeric attribute value is greater than or equal to the target.</summary>
   GreaterThanOrEqual = 8,

   /// <summary>Numeric attribute value is strictly less than the target.</summary>
   LessThan = 9,

   /// <summary>Numeric attribute value is less than or equal to the target.</summary>
   LessThanOrEqual = 10,

   /// <summary>Semantic version attribute is greater than or equal to the target version.</summary>
   SemVerAtLeast = 11,

   /// <summary>Semantic version attribute is strictly lower than the target version.</summary>
   SemVerBelow = 12,

   /// <summary>Attribute exists and is non-empty.</summary>
   Exists = 13,

   /// <summary>Attribute is absent or empty.</summary>
   NotExists = 14
}
