using System.Globalization;
using Beskar.FeatureFlags.Bucketing;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Evaluation;

/// <summary>
/// Allocation-free span-based rule, condition, and weighted rollout evaluator.
/// </summary>
internal static class FlagRuleEvaluator
{
   public static bool MatchesRule(FlagRule rule, FlagContext context)
   {
      var conditions = rule.Conditions;

      for (var i = 0; i < conditions.Count; i++)
      {
         if (!MatchesCondition(conditions[i], context))
         {
            return false;
         }
      }

      return true;
   }

   public static bool MatchesCondition(FlagCondition condition, FlagContext context)
   {
      var hasAttr = context.TryGetAttribute(condition.Attribute.AsSpan(), out var actual);

      if (condition.Operator == FlagRuleOperator.Exists)
      {
         return hasAttr && !actual.IsEmpty;
      }

      if (condition.Operator == FlagRuleOperator.NotExists)
      {
         return !hasAttr || actual.IsEmpty;
      }

      if (!hasAttr)
      {
         return condition.Operator is FlagRuleOperator.NotEquals or FlagRuleOperator.NotIn;
      }

      var comparison = condition.CaseSensitive
         ? StringComparison.Ordinal
         : StringComparison.OrdinalIgnoreCase;

      var target = condition.Value is not null ? condition.Value.AsSpan() : default;

      return condition.Operator switch
      {
         FlagRuleOperator.Equals => actual.Equals(target, comparison),
         FlagRuleOperator.NotEquals => !actual.Equals(target, comparison),
         FlagRuleOperator.In => ContainsSpan(condition.Values, actual, comparison),
         FlagRuleOperator.NotIn => !ContainsSpan(condition.Values, actual, comparison),
         FlagRuleOperator.StartsWith => actual.StartsWith(target, comparison),
         FlagRuleOperator.EndsWith => actual.EndsWith(target, comparison),
         FlagRuleOperator.Contains => actual.Contains(target, comparison),
         FlagRuleOperator.GreaterThan => CompareNumbers(actual, target, out var gt) && gt > 0,
         FlagRuleOperator.GreaterThanOrEqual => CompareNumbers(actual, target, out var gte) && gte >= 0,
         FlagRuleOperator.LessThan => CompareNumbers(actual, target, out var lt) && lt < 0,
         FlagRuleOperator.LessThanOrEqual => CompareNumbers(actual, target, out var lte) && lte <= 0,
         FlagRuleOperator.SemVerAtLeast => SemVerComparer.TryCompare(actual, target, out var svGte) && svGte >= 0,
         FlagRuleOperator.SemVerBelow => SemVerComparer.TryCompare(actual, target, out var svLt) && svLt < 0,
         _ => false
      };
   }

   public static bool TrySelectVariant(
      FlagDefinition definition,
      IReadOnlyList<FlagVariantWeight> variants,
      string? bucketAttributeOverride,
      FlagContext context,
      IFlagBucketer bucketer,
      out FlagVariantWeight? selected)
   {
      selected = null;

      if (variants.Count == 0)
      {
         return false;
      }

      var attribute = string.IsNullOrEmpty(bucketAttributeOverride)
         ? definition.BucketAttribute
         : bucketAttributeOverride;

      var subjectKey = context.ResolveBucketKey(attribute.AsSpan());

      if (subjectKey.IsEmpty)
      {
         return false;
      }

      var salt = definition.BucketingSalt is not null ? definition.BucketingSalt.AsSpan() : default;
      var bucket = bucketer.ComputeBucket(definition.Key.AsSpan(), subjectKey, salt);
      var cumulative = 0;

      for (var i = 0; i < variants.Count; i++)
      {
         var weight = variants[i].WeightBasisPoints;

         if (weight <= 0)
         {
            continue;
         }

         cumulative += weight;

         if (bucket < cumulative)
         {
            selected = variants[i];
            return true;
         }
      }

      return false;
   }

   public static bool IsInsideRollout(
      FlagDefinition definition,
      int rolloutBasisPoints,
      string? bucketAttributeOverride,
      FlagContext context,
      IFlagBucketer bucketer)
   {
      if (rolloutBasisPoints <= 0)
      {
         return false;
      }

      if (rolloutBasisPoints >= 10_000)
      {
         return true;
      }

      var attribute = string.IsNullOrEmpty(bucketAttributeOverride)
         ? definition.BucketAttribute
         : bucketAttributeOverride;

      var subjectKey = context.ResolveBucketKey(attribute.AsSpan());

      if (subjectKey.IsEmpty)
      {
         return false;
      }

      var salt = definition.BucketingSalt is not null ? definition.BucketingSalt.AsSpan() : default;
      var bucket = bucketer.ComputeBucket(definition.Key.AsSpan(), subjectKey, salt);

      return bucket < rolloutBasisPoints;
   }

   private static bool ContainsSpan(
      IReadOnlyList<string>? values,
      ReadOnlySpan<char> actual,
      StringComparison comparison)
   {
      if (values is null || values.Count == 0)
      {
         return false;
      }

      for (var i = 0; i < values.Count; i++)
      {
         if (actual.Equals(values[i].AsSpan(), comparison))
         {
            return true;
         }
      }

      return false;
   }

   private static bool CompareNumbers(
      ReadOnlySpan<char> actual,
      ReadOnlySpan<char> target,
      out int comparison)
   {
      if (double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out var left)
         && double.TryParse(target, NumberStyles.Float, CultureInfo.InvariantCulture, out var right)
         && double.IsFinite(left)
         && double.IsFinite(right))
      {
         comparison = left.CompareTo(right);
         return true;
      }

      comparison = 0;
      return false;
   }
}
