using Microsoft.CodeAnalysis;

namespace Beskar.FeatureFlags.Generator;

public sealed partial class FlagsGenerator
{
   private const string FlagSetAttributeMetadataName = "Beskar.FeatureFlags.Contracts.Attributes.FlagSetAttribute";
   private const string FeatureFlagAttributeMetadataName = "Beskar.FeatureFlags.Contracts.Attributes.FeatureFlagAttribute";
   private const string LiveConfigAttributeMetadataName = "Beskar.FeatureFlags.Contracts.Attributes.LiveConfigAttribute";
   private const string FlagContextMetadataName = "Beskar.FeatureFlags.Contracts.Models.FlagContext";
   private const string FlagEvaluatorMetadataName = "Beskar.FeatureFlags.Contracts.Interfaces.IFlagEvaluator";
   private const string TimeSpanMetadataName = "System.TimeSpan";
   private const string DateTimeOffsetMetadataName = "System.DateTimeOffset";

   private static AttributeData? FindAttribute(ISymbol symbol, string metadataName)
   {
      var attributes = symbol.GetAttributes();

      for (var i = 0; i < attributes.Length; i++)
      {
         var attributeClass = attributes[i].AttributeClass;

         if (attributeClass is not null && MatchesMetadataName(attributeClass, metadataName))
         {
            return attributes[i];
         }
      }

      return null;
   }

   private static bool MatchesMetadataName(INamedTypeSymbol symbol, string expectedFullName)
   {
      var fullName = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

      if (fullName.StartsWith("global::", StringComparison.Ordinal))
      {
         return fullName.AsSpan(8).Equals(expectedFullName.AsSpan(), StringComparison.Ordinal);
      }

      return string.Equals(fullName, expectedFullName, StringComparison.Ordinal);
   }

   private static bool TryGetNamedString(AttributeData attribute, string name, out string? value)
   {
      var namedArgs = attribute.NamedArguments;

      for (var i = 0; i < namedArgs.Length; i++)
      {
         if (string.Equals(namedArgs[i].Key, name, StringComparison.Ordinal))
         {
            value = namedArgs[i].Value.Value as string;
            return true;
         }
      }

      value = null;
      return false;
   }

   private static bool TryGetNamedBool(AttributeData attribute, string name, out bool value)
   {
      var namedArgs = attribute.NamedArguments;

      for (var i = 0; i < namedArgs.Length; i++)
      {
         if (string.Equals(namedArgs[i].Key, name, StringComparison.Ordinal)
            && namedArgs[i].Value.Value is bool b)
         {
            value = b;
            return true;
         }
      }

      value = false;
      return false;
   }

   private static bool TryGetNamedDouble(AttributeData attribute, string name, out double value)
   {
      var namedArgs = attribute.NamedArguments;

      for (var i = 0; i < namedArgs.Length; i++)
      {
         if (string.Equals(namedArgs[i].Key, name, StringComparison.Ordinal))
         {
            if (namedArgs[i].Value.Value is double d && !double.IsNaN(d))
            {
               value = d;
               return true;
            }

            if (namedArgs[i].Value.Value is int iv)
            {
               value = iv;
               return true;
            }

            if (namedArgs[i].Value.Value is long lv)
            {
               value = lv;
               return true;
            }
         }
      }

      value = double.NaN;
      return false;
   }

   private static bool TryGetNamedConstant(AttributeData attribute, string name, out TypedConstant constant)
   {
      var namedArgs = attribute.NamedArguments;

      for (var i = 0; i < namedArgs.Length; i++)
      {
         if (string.Equals(namedArgs[i].Key, name, StringComparison.Ordinal))
         {
            constant = namedArgs[i].Value;
            return true;
         }
      }

      constant = default;
      return false;
   }

   private static string[] GetNamedStringArray(AttributeData attribute, string name)
   {
      var namedArgs = attribute.NamedArguments;

      for (var i = 0; i < namedArgs.Length; i++)
      {
         if (string.Equals(namedArgs[i].Key, name, StringComparison.Ordinal)
            && namedArgs[i].Value.Kind == TypedConstantKind.Array
            && !namedArgs[i].Value.Values.IsDefaultOrEmpty)
         {
            var source = namedArgs[i].Value.Values;
            var result = new List<string>(source.Length);

            for (var j = 0; j < source.Length; j++)
            {
               if (source[j].Value is string s && !string.IsNullOrWhiteSpace(s))
               {
                  result.Add(s);
               }
            }

            return result.ToArray();
         }
      }

      return [];
   }
}
