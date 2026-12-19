using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Stores;

namespace Beskar.FeatureFlags.Tests;

public sealed class RuleOperatorsComprehensiveTests
{
   [Test]
   [Arguments(FlagRuleOperator.Equals, "eu-west", "EU-WEST", false, true)]
   [Arguments(FlagRuleOperator.Equals, "eu-west", "EU-WEST", true, false)]
   [Arguments(FlagRuleOperator.Equals, "eu-west", "eu-west", true, true)]
   [Arguments(FlagRuleOperator.Equals, "eu-west", null, false, false)]
   [Arguments(FlagRuleOperator.NotEquals, "eu-west", "us-east", false, true)]
   [Arguments(FlagRuleOperator.NotEquals, "eu-west", "EU-WEST", false, false)]
   [Arguments(FlagRuleOperator.NotEquals, "eu-west", "EU-WEST", true, true)]
   [Arguments(FlagRuleOperator.NotEquals, "eu-west", null, false, true)]
   [Arguments(FlagRuleOperator.StartsWith, "ops@", "OPS@acme.io", false, true)]
   [Arguments(FlagRuleOperator.StartsWith, "ops@", "OPS@acme.io", true, false)]
   [Arguments(FlagRuleOperator.StartsWith, "ops@", "ops@acme.io", true, true)]
   [Arguments(FlagRuleOperator.StartsWith, "ops@", null, false, false)]
   [Arguments(FlagRuleOperator.EndsWith, "@acme.io", "user@ACME.IO", false, true)]
   [Arguments(FlagRuleOperator.EndsWith, "@acme.io", "user@ACME.IO", true, false)]
   [Arguments(FlagRuleOperator.EndsWith, "@acme.io", "user@acme.io", true, true)]
   [Arguments(FlagRuleOperator.EndsWith, "@acme.io", null, false, false)]
   [Arguments(FlagRuleOperator.Contains, "enter", "ENTERPRISE", false, true)]
   [Arguments(FlagRuleOperator.Contains, "enter", "ENTERPRISE", true, false)]
   [Arguments(FlagRuleOperator.Contains, "enter", "enterprise", true, true)]
   [Arguments(FlagRuleOperator.Contains, "enter", null, false, false)]
   [Arguments(FlagRuleOperator.Exists, null, "present", false, true)]
   [Arguments(FlagRuleOperator.Exists, null, "", false, false)]
   [Arguments(FlagRuleOperator.Exists, null, null, false, false)]
   [Arguments(FlagRuleOperator.NotExists, null, "present", false, false)]
   [Arguments(FlagRuleOperator.NotExists, null, "", false, true)]
   [Arguments(FlagRuleOperator.NotExists, null, null, false, true)]
   public async Task StringAndExistenceOperatorsEvaluateAccurately(
      FlagRuleOperator op,
      string? target,
      string? actual,
      bool caseSensitive,
      bool expectedMatch)
   {
      var condition = new FlagCondition
      {
         Attribute = "attr",
         Operator = op,
         Value = target,
         CaseSensitive = caseSensitive
      };

      var ctx = actual is not null
         ? FlagContext.Empty.WithAttribute("attr", actual)
         : FlagContext.Empty;

      var matched = await EvaluateSingleConditionAsync(condition, ctx);

      await Assert.That(matched).IsEqualTo(expectedMatch);
   }

   [Test]
   [Arguments(FlagRuleOperator.In, "PRO", false, true)]
   [Arguments(FlagRuleOperator.In, "PRO", true, false)]
   [Arguments(FlagRuleOperator.In, "pro", true, true)]
   [Arguments(FlagRuleOperator.In, "starter", false, false)]
   [Arguments(FlagRuleOperator.In, null, false, false)]
   [Arguments(FlagRuleOperator.NotIn, "PRO", false, false)]
   [Arguments(FlagRuleOperator.NotIn, "PRO", true, true)]
   [Arguments(FlagRuleOperator.NotIn, "pro", true, false)]
   [Arguments(FlagRuleOperator.NotIn, "starter", false, true)]
   [Arguments(FlagRuleOperator.NotIn, null, false, true)]
   public async Task SetMembershipOperatorsRespectCaseSensitivityAndMissingAttributes(
      FlagRuleOperator op,
      string? actual,
      bool caseSensitive,
      bool expectedMatch)
   {
      var condition = new FlagCondition
      {
         Attribute = "plan",
         Operator = op,
         Values = ["pro", "enterprise"],
         CaseSensitive = caseSensitive
      };

      var ctx = actual is not null
         ? FlagContext.Empty.WithAttribute("plan", actual)
         : FlagContext.Empty;

      var matched = await EvaluateSingleConditionAsync(condition, ctx);

      await Assert.That(matched).IsEqualTo(expectedMatch);
   }

   [Test]
   [Arguments(FlagRuleOperator.GreaterThan, "10", "10.001", true)]
   [Arguments(FlagRuleOperator.GreaterThan, "10", "10", false)]
   [Arguments(FlagRuleOperator.GreaterThan, "10", "9.999", false)]
   [Arguments(FlagRuleOperator.GreaterThan, "-5", "-4", true)]
   [Arguments(FlagRuleOperator.GreaterThan, "1e3", "1001", true)]
   [Arguments(FlagRuleOperator.GreaterThan, "10", "NaN", false)]
   [Arguments(FlagRuleOperator.GreaterThan, "10", "Infinity", false)]
   [Arguments(FlagRuleOperator.GreaterThan, "10", "-Infinity", false)]
   [Arguments(FlagRuleOperator.GreaterThan, "NaN", "10", false)]
   [Arguments(FlagRuleOperator.GreaterThan, "10", "abc", false)]
   [Arguments(FlagRuleOperator.GreaterThan, "10", null, false)]
   [Arguments(FlagRuleOperator.GreaterThanOrEqual, "10", "10", true)]
   [Arguments(FlagRuleOperator.GreaterThanOrEqual, "10", "11", true)]
   [Arguments(FlagRuleOperator.GreaterThanOrEqual, "10", "9", false)]
   [Arguments(FlagRuleOperator.GreaterThanOrEqual, "10", "NaN", false)]
   [Arguments(FlagRuleOperator.GreaterThanOrEqual, "10", "Infinity", false)]
   [Arguments(FlagRuleOperator.LessThan, "10", "9.999", true)]
   [Arguments(FlagRuleOperator.LessThan, "10", "10", false)]
   [Arguments(FlagRuleOperator.LessThan, "10", "10.001", false)]
   [Arguments(FlagRuleOperator.LessThan, "-5", "-6", true)]
   [Arguments(FlagRuleOperator.LessThan, "10", "NaN", false)]
   [Arguments(FlagRuleOperator.LessThan, "10", "-Infinity", false)]
   [Arguments(FlagRuleOperator.LessThan, "10", "Infinity", false)]
   [Arguments(FlagRuleOperator.LessThan, "NaN", "10", false)]
   [Arguments(FlagRuleOperator.LessThan, "10", null, false)]
   [Arguments(FlagRuleOperator.LessThanOrEqual, "10", "10", true)]
   [Arguments(FlagRuleOperator.LessThanOrEqual, "10", "9", true)]
   [Arguments(FlagRuleOperator.LessThanOrEqual, "10", "11", false)]
   [Arguments(FlagRuleOperator.LessThanOrEqual, "10", "NaN", false)]
   [Arguments(FlagRuleOperator.LessThanOrEqual, "10", "-Infinity", false)]
   public async Task NumericComparisonOperatorsHandleBoundariesNegativesAndNonFiniteInputs(
      FlagRuleOperator op,
      string target,
      string? actual,
      bool expectedMatch)
   {
      var condition = new FlagCondition
      {
         Attribute = "score",
         Operator = op,
         Value = target
      };

      var ctx = actual is not null
         ? FlagContext.Empty.WithAttribute("score", actual)
         : FlagContext.Empty;

      var matched = await EvaluateSingleConditionAsync(condition, ctx);

      await Assert.That(matched).IsEqualTo(expectedMatch);
   }

   [Test]
   [Arguments(FlagRuleOperator.SemVerAtLeast, "2.0.0", "2.0.0", true)]
   [Arguments(FlagRuleOperator.SemVerAtLeast, "2.0.0", "2.0.1", true)]
   [Arguments(FlagRuleOperator.SemVerAtLeast, "2.0.0", "2.0.0-rc.1", false)]
   [Arguments(FlagRuleOperator.SemVerAtLeast, "2.0.0-beta.2", "2.0.0-beta.10", true)]
   [Arguments(FlagRuleOperator.SemVerAtLeast, "2.0.0-beta.10", "2.0.0-beta.2", false)]
   [Arguments(FlagRuleOperator.SemVerAtLeast, "2.0.0", "v2.0.0+build.5", true)]
   [Arguments(FlagRuleOperator.SemVerAtLeast, "2.0.0", "invalid", false)]
   [Arguments(FlagRuleOperator.SemVerAtLeast, "invalid", "2.0.0", false)]
   [Arguments(FlagRuleOperator.SemVerAtLeast, "2.0.0", null, false)]
   [Arguments(FlagRuleOperator.SemVerBelow, "2.0.0", "1.9.9", true)]
   [Arguments(FlagRuleOperator.SemVerBelow, "2.0.0", "2.0.0-rc.9", true)]
   [Arguments(FlagRuleOperator.SemVerBelow, "2.0.0", "2.0.0", false)]
   [Arguments(FlagRuleOperator.SemVerBelow, "2.0.0-beta.10", "2.0.0-beta.2", true)]
   [Arguments(FlagRuleOperator.SemVerBelow, "2.0.0-beta.2", "2.0.0-beta.10", false)]
   [Arguments(FlagRuleOperator.SemVerBelow, "2.0.0", "invalid", false)]
   [Arguments(FlagRuleOperator.SemVerBelow, "2.0.0", null, false)]
   public async Task SemVerOperatorsEvaluatePreReleaseAndInvalidInputsAccurately(
      FlagRuleOperator op,
      string target,
      string? actual,
      bool expectedMatch)
   {
      var condition = new FlagCondition
      {
         Attribute = "version",
         Operator = op,
         Value = target
      };

      var ctx = actual is not null
         ? new FlagContext { AppVersion = actual }
         : FlagContext.Empty;

      var matched = await EvaluateSingleConditionAsync(condition, ctx);

      await Assert.That(matched).IsEqualTo(expectedMatch);
   }

   [Test]
   public async Task FirstMatchingRuleWinsEmptyConditionRuleMatchesAllAndNoneServeFallsBackToFallthrough()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      await store.SetAsync(new FlagDefinition
      {
         Key = "order.test",
         ValueKind = FlagValueKind.String,
         Enabled = true,
         FallthroughValue = "default-fallthrough",
         Rules =
         [
            new FlagRule
            {
               Id = "specific-rule",
               ServeValue = FlagValue.None,
               VariantKey = "inherited",
               Conditions = [FlagCondition.Equal("tenantId", "acme")]
            },
            new FlagRule
            {
               Id = "catch-all",
               ServeValue = "matched-catch-all",
               VariantKey = "all",
               Conditions = []
            },
            new FlagRule
            {
               Id = "unreachable",
               ServeValue = "never",
               Conditions = []
            }
         ]
      });

      var acmeEval = evaluator.EvaluateString("order.test", "def", FlagContext.ForTenant("acme"));
      var otherEval = evaluator.EvaluateString("order.test", "def", FlagContext.ForTenant("other"));

      await Assert.That(acmeEval.RuleId).IsEqualTo("specific-rule");
      await Assert.That(acmeEval.Value).IsEqualTo("default-fallthrough");
      await Assert.That(acmeEval.VariantKey).IsEqualTo("inherited");
      await Assert.That(acmeEval.Reason).IsEqualTo(FlagEvaluationReason.RuleMatch);

      await Assert.That(otherEval.RuleId).IsEqualTo("catch-all");
      await Assert.That(otherEval.Value).IsEqualTo("matched-catch-all");
      await Assert.That(otherEval.Reason).IsEqualTo(FlagEvaluationReason.RuleMatch);
   }

   [Test]
   public async Task UnknownOperatorEnumValueFailsClosed()
   {
      var condition = new FlagCondition
      {
         Attribute = "a",
         Operator = (FlagRuleOperator)255,
         Value = "x"
      };

      var matched = await EvaluateSingleConditionAsync(condition, FlagContext.Empty.WithAttribute("a", "x"));

      await Assert.That(matched).IsFalse();
   }

   private static async ValueTask<bool> EvaluateSingleConditionAsync(FlagCondition condition, FlagContext context)
   {
      var store = new InMemoryFlagStore();
      await store.SetAsync(new FlagDefinition
      {
         Key = "op.check",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         FallthroughValue = FlagValue.False,
         Rules =
         [
            new FlagRule
            {
               Id = "r1",
               ServeValue = FlagValue.True,
               Conditions = [condition]
            }
         ]
      });

      var evaluator = new FlagEvaluator(store);
      var result = evaluator.EvaluateBool("op.check", false, context);
      return result.Reason == FlagEvaluationReason.RuleMatch && result.Value;
   }
}
