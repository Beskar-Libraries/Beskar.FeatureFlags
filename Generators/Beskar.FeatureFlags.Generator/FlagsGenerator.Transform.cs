using System.Globalization;
using System.Text;
using Beskar.FeatureFlags.Generator.Helpers.Diagnostics;
using Beskar.FeatureFlags.Generator.Helpers.Memory;
using Beskar.FeatureFlags.Generator.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Beskar.FeatureFlags.Generator;

public sealed partial class FlagsGenerator
{
   private static MaybeSpec<FlagSetSpec> TransformFlagSet(
      GeneratorAttributeSyntaxContext context,
      CancellationToken ct)
   {
      ct.ThrowIfCancellationRequested();

      if (context.TargetNode is not TypeDeclarationSyntax typeSyntax
         || context.TargetSymbol is not INamedTypeSymbol typeSymbol)
      {
         return DiagnosticBuilder<FlagSetSpec>.CreateEmpty();
      }

      using var diagnostics = DiagnosticBuilder<FlagSetSpec>.Create();

      if (!HasModifier(typeSyntax.Modifiers, SyntaxKind.PartialKeyword))
      {
         diagnostics.Add(
            MustBePartialRule.Id,
            typeSyntax.Identifier.GetLocation(),
            typeSymbol.Name);

         return diagnostics.Build();
      }

      var containingTypes = CollectContainingTypes(typeSyntax, typeSymbol, diagnostics);

      if (diagnostics.HasDiagnostics)
      {
         return diagnostics.Build();
      }

      var flagSetAttr = context.Attributes[0];
      TryGetNamedString(flagSetAttr, "Prefix", out var prefix);
      TryGetNamedString(flagSetAttr, "Namespace", out var flagNamespace);

      flagNamespace = string.IsNullOrWhiteSpace(flagNamespace) ? "default" : flagNamespace!.Trim();
      prefix = string.IsNullOrWhiteSpace(prefix) ? null : prefix!.Trim();

      var members = new List<FlagMemberSpec>();
      var seenKeys = new HashSet<string>(StringComparer.Ordinal);
      var typeMembers = typeSymbol.GetMembers();

      for (var i = 0; i < typeMembers.Length; i++)
      {
         ct.ThrowIfCancellationRequested();

         if (typeMembers[i] is not IMethodSymbol method || method.MethodKind != MethodKind.Ordinary)
         {
            continue;
         }

         var featureAttr = FindAttribute(method, FeatureFlagAttributeMetadataName);
         var configAttr = FindAttribute(method, LiveConfigAttributeMetadataName);

         if (featureAttr is null && configAttr is null)
         {
            continue;
         }

         var memberLocation = method.Locations.Length > 0 ? method.Locations[0] : typeSyntax.Identifier.GetLocation();

         if (featureAttr is not null && configAttr is not null)
         {
            diagnostics.Add(ConflictingAttributesRule.Id, memberLocation, method.Name);
            continue;
         }

         var isLiveConfig = configAttr is not null;
         var attr = isLiveConfig ? configAttr! : featureAttr!;

         if (!ValidateMethodSignature(
            method,
            out var hasContextParam,
            out var contextParamName,
            out var contextParamIsNullable,
            out var contextParamHasDefault))
         {
            diagnostics.Add(InvalidMethodSignatureRule.Id, memberLocation, method.Name);
            continue;
         }

         var rawKey = attr.ConstructorArguments.Length > 0
            ? attr.ConstructorArguments[0].Value as string
            : null;

         var fullKey = BuildFullKey(prefix, rawKey);

         if (!IsValidFlagKey(fullKey))
         {
            diagnostics.Add(InvalidFlagKeyRule.Id, memberLocation, fullKey ?? string.Empty);
            continue;
         }

         if (!seenKeys.Add(fullKey!))
         {
            diagnostics.Add(DuplicateFlagKeyRule.Id, memberLocation, fullKey!, typeSymbol.Name);
            continue;
         }

         var isJsonConfig = isLiveConfig && TryGetNamedBool(attr, "IsJson", out var isJsonFlag) && isJsonFlag;

         if (!TryClassifyReturnType(method.ReturnType, isJsonConfig, out var valueTypeKind, out var enumMembers))
         {
            diagnostics.Add(
               UnsupportedFlagTypeRule.Id,
               memberLocation,
               method.Name,
               method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));

            continue;
         }

         if (!TryBuildDefaultValue(
                attr,
                valueTypeKind,
                method.ReturnType,
                enumMembers,
                out var defaultLiteral,
                out var defaultIsStaticReadonly,
                out var defaultFlagValueExpr))
         {
            diagnostics.Add(
               InvalidDefaultValueRule.Id,
               memberLocation,
               method.Name,
               method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));

            continue;
         }

         var minValue = double.NaN;
         var maxValue = double.NaN;
         var hasMinValue = isLiveConfig && TryGetNamedDouble(attr, "MinValue", out minValue);
         var hasMaxValue = isLiveConfig && TryGetNamedDouble(attr, "MaxValue", out maxValue);

         if ((hasMinValue && !IsValidBoundForType(valueTypeKind, minValue))
            || (hasMaxValue && !IsValidBoundForType(valueTypeKind, maxValue))
            || (hasMinValue && hasMaxValue && minValue > maxValue))
         {
            diagnostics.Add(
               InvalidBoundsRule.Id,
               memberLocation,
               method.Name,
               hasMinValue ? minValue.ToString("R", CultureInfo.InvariantCulture) : "unset",
               hasMaxValue ? maxValue.ToString("R", CultureInfo.InvariantCulture) : "unset");

            continue;
         }

         TryGetNamedString(attr, "Description", out var description);
         TryGetNamedString(attr, "Category", out var category);
         TryGetNamedString(attr, "BucketAttribute", out var bucketAttr);

         var defaultBucket = isLiveConfig ? "tenantId" : "userId";
         bucketAttr = string.IsNullOrWhiteSpace(bucketAttr) ? defaultBucket : bucketAttr!.Trim();

         var tags = GetNamedStringArray(attr, "Tags");

         members.Add(new FlagMemberSpec(
            MethodName: method.Name,
            FullKey: fullKey!,
            Accessibility: FormatAccessibility(method.DeclaredAccessibility),
            ValueTypeKind: valueTypeKind,
            ReturnTypeFullName: method.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            DefaultLiteral: defaultLiteral,
            DefaultIsStaticReadonly: defaultIsStaticReadonly,
            DefaultFlagValueExpression: defaultFlagValueExpr,
            HasContextParameter: hasContextParam,
            ContextParameterName: contextParamName,
            ContextParameterIsNullable: contextParamIsNullable,
            ContextParameterHasDefault: contextParamHasDefault,
            IsLiveConfig: isLiveConfig,
            HasMinValue: hasMinValue,
            MinValue: minValue,
            HasMaxValue: hasMaxValue,
            MaxValue: maxValue,
            Description: description,
            Category: category,
            BucketAttribute: bucketAttr,
            Tags: new SequenceArray<string>(tags),
            EnumMembers: new SequenceArray<EnumMemberSpec>(enumMembers)));
      }

      if (diagnostics.HasDiagnostics)
      {
         return diagnostics.Build();
      }

      var ns = typeSymbol.ContainingNamespace.IsGlobalNamespace
         ? null
         : typeSymbol.ContainingNamespace.ToDisplayString();

      var hintName = BuildHintName(ns, containingTypes, typeSymbol.Name);
      var typeKeyword = ResolveTypeKeyword(typeSyntax);
      var modifiers = ResolveExtraModifiers(typeSyntax);
      var hasEvaluatorCtor = HasExistingEvaluatorConstructor(typeSymbol);
      var hasEvaluatorField = HasExistingEvaluatorField(typeSymbol);
      var primaryCtorParam = FindPrimaryConstructorEvaluatorParameterName(typeSyntax, typeSymbol);

      var spec = new FlagSetSpec(
         Namespace: ns,
         ContainingTypes: new SequenceArray<ContainingTypeSpec>(containingTypes),
         TypeName: typeSymbol.Name,
         TypeKeyword: typeKeyword,
         Accessibility: FormatAccessibility(typeSymbol.DeclaredAccessibility),
         Modifiers: modifiers,
         HintName: hintName,
         FlagNamespace: flagNamespace,
         HasEvaluatorConstructor: hasEvaluatorCtor,
         HasEvaluatorField: hasEvaluatorField,
         PrimaryConstructorEvaluatorParameterName: primaryCtorParam,
         Members: new SequenceArray<FlagMemberSpec>(members.ToArray()));

      return diagnostics.Build(spec);
   }

   private static bool HasModifier(SyntaxTokenList modifiers, SyntaxKind kind)
   {
      for (var i = 0; i < modifiers.Count; i++)
      {
         if (modifiers[i].IsKind(kind))
         {
            return true;
         }
      }

      return false;
   }

   private static bool ValidateMethodSignature(
      IMethodSymbol method,
      out bool hasContextParam,
      out string? contextParamName,
      out bool contextParamIsNullable,
      out bool contextParamHasDefault)
   {
      hasContextParam = false;
      contextParamName = null;
      contextParamIsNullable = false;
      contextParamHasDefault = false;

      if (method.IsStatic
         || method.IsGenericMethod
         || !method.IsPartialDefinition
         || method.ReturnsVoid)
      {
         return false;
      }

      if (method.Parameters.Length == 0)
      {
         return true;
      }

      if (method.Parameters.Length == 1)
      {
         var param = method.Parameters[0];

         if (param.RefKind != RefKind.None)
         {
            return false;
         }

         if (param.Type is INamedTypeSymbol paramType && MatchesMetadataName(paramType, FlagContextMetadataName))
         {
            hasContextParam = true;
            contextParamName = param.Name;
            contextParamIsNullable = param.NullableAnnotation != NullableAnnotation.NotAnnotated;
            contextParamHasDefault = param.HasExplicitDefaultValue;
            return true;
         }
      }

      return false;
   }

   private static string? BuildFullKey(string? prefix, string? rawKey)
   {
      if (string.IsNullOrWhiteSpace(rawKey))
      {
         return null;
      }

      var trimmedKey = rawKey!.Trim();

      if (string.IsNullOrEmpty(prefix))
      {
         return trimmedKey;
      }

      return string.Concat(prefix, ".", trimmedKey);
   }

   private static bool IsValidFlagKey(string? key)
   {
      if (string.IsNullOrWhiteSpace(key))
      {
         return false;
      }

      for (var i = 0; i < key!.Length; i++)
      {
         var ch = key[i];
         var valid = (ch >= 'a' && ch <= 'z')
            || (ch >= 'A' && ch <= 'Z')
            || (ch >= '0' && ch <= '9')
            || ch is '.' or '-' or '_' or ':' or '/';

         if (!valid)
         {
            return false;
         }
      }

      return true;
   }

   private static bool TryClassifyReturnType(
      ITypeSymbol returnType,
      bool isJsonConfig,
      out FlagValueTypeKind kind,
      out EnumMemberSpec[] enumMembers)
   {
      enumMembers = [];

      switch (returnType.SpecialType)
      {
         case SpecialType.System_Boolean:
            kind = FlagValueTypeKind.Boolean;
            return true;

         case SpecialType.System_Int32:
            kind = FlagValueTypeKind.Int32;
            return true;

         case SpecialType.System_Int64:
            kind = FlagValueTypeKind.Int64;
            return true;

         case SpecialType.System_Double:
            kind = FlagValueTypeKind.Double;
            return true;

         case SpecialType.System_Decimal:
            kind = FlagValueTypeKind.Decimal;
            return true;

         case SpecialType.System_String:
            kind = isJsonConfig ? FlagValueTypeKind.Json : FlagValueTypeKind.String;
            return true;
      }

      if (returnType is INamedTypeSymbol named)
      {
         if (MatchesMetadataName(named, TimeSpanMetadataName))
         {
            kind = FlagValueTypeKind.TimeSpan;
            return true;
         }

         if (MatchesMetadataName(named, DateTimeOffsetMetadataName))
         {
            kind = FlagValueTypeKind.DateTimeOffset;
            return true;
         }

         if (named.TypeKind == TypeKind.Enum)
         {
            var fields = named.GetMembers();
            var list = new List<EnumMemberSpec>();

            for (var i = 0; i < fields.Length; i++)
            {
               if (fields[i] is IFieldSymbol { IsConst: true, HasConstantValue: true } field
                  && field.ConstantValue is not null)
               {
                  ExtractEnumConstant(field.ConstantValue, out var signedValue, out var unsignedValue, out var isUnsigned);
                  list.Add(new EnumMemberSpec(field.Name, signedValue, unsignedValue, isUnsigned));
               }
            }

            enumMembers = list.ToArray();
            kind = FlagValueTypeKind.Enum;
            return true;
         }
      }

      kind = default;
      return false;
   }

   private static bool TryBuildDefaultValue(
      AttributeData attr,
      FlagValueTypeKind kind,
      ITypeSymbol returnType,
      EnumMemberSpec[] enumMembers,
      out string defaultLiteral,
      out bool defaultIsStaticReadonly,
      out string defaultFlagValueExpr)
   {
      defaultIsStaticReadonly = false;

      var hasExplicit = TryGetNamedConstant(attr, "DefaultValue", out var constant)
         && !constant.IsNull
         && constant.Value is not null;

      switch (kind)
      {
         case FlagValueTypeKind.Boolean:
         {
            if (!hasExplicit)
            {
               defaultLiteral = "false";
               defaultFlagValueExpr = "FlagValue.False";
               return true;
            }

            if (constant.Value is bool b)
            {
               defaultLiteral = b ? "true" : "false";
               defaultFlagValueExpr = b ? "FlagValue.True" : "FlagValue.False";
               return true;
            }

            break;
         }

         case FlagValueTypeKind.Int32:
         {
            if (!hasExplicit)
            {
               defaultLiteral = "0";
               defaultFlagValueExpr = "FlagValue.FromInt32(0)";
               return true;
            }

            if (constant.Value is int iv)
            {
               var formatted = iv.ToString(CultureInfo.InvariantCulture);
               defaultLiteral = formatted;
               defaultFlagValueExpr = $"FlagValue.FromInt32({formatted})";
               return true;
            }

            break;
         }

         case FlagValueTypeKind.Int64:
         {
            if (!hasExplicit)
            {
               defaultLiteral = "0L";
               defaultFlagValueExpr = "FlagValue.FromInt64(0L)";
               return true;
            }

            if (constant.Value is long lv)
            {
               var formatted = lv.ToString(CultureInfo.InvariantCulture) + "L";
               defaultLiteral = formatted;
               defaultFlagValueExpr = $"FlagValue.FromInt64({formatted})";
               return true;
            }

            if (constant.Value is int iv)
            {
               var formatted = iv.ToString(CultureInfo.InvariantCulture) + "L";
               defaultLiteral = formatted;
               defaultFlagValueExpr = $"FlagValue.FromInt64({formatted})";
               return true;
            }

            break;
         }

         case FlagValueTypeKind.Double:
         {
            if (!hasExplicit)
            {
               defaultLiteral = "0d";
               defaultFlagValueExpr = "FlagValue.FromDouble(0d)";
               return true;
            }

            if (constant.Value is double dv && !double.IsNaN(dv) && !double.IsInfinity(dv))
            {
               var formatted = FormatDoubleLiteral(dv);
               defaultLiteral = formatted;
               defaultFlagValueExpr = $"FlagValue.FromDouble({formatted})";
               return true;
            }

            if (constant.Value is int iv)
            {
               var formatted = iv.ToString(CultureInfo.InvariantCulture) + "d";
               defaultLiteral = formatted;
               defaultFlagValueExpr = $"FlagValue.FromDouble({formatted})";
               return true;
            }

            if (constant.Value is long lv)
            {
               var formatted = lv.ToString(CultureInfo.InvariantCulture) + "d";
               defaultLiteral = formatted;
               defaultFlagValueExpr = $"FlagValue.FromDouble({formatted})";
               return true;
            }

            break;
         }

         case FlagValueTypeKind.Decimal:
         {
            if (!hasExplicit)
            {
               defaultLiteral = "0m";
               defaultFlagValueExpr = "FlagValue.FromDecimal(0m)";
               return true;
            }

            decimal parsedDecimal;

            if (constant.Value is string strVal
               && decimal.TryParse(strVal, NumberStyles.Number, CultureInfo.InvariantCulture, out parsedDecimal))
            {
               var formatted = parsedDecimal.ToString(CultureInfo.InvariantCulture) + "m";
               defaultLiteral = formatted;
               defaultFlagValueExpr = $"FlagValue.FromDecimal({formatted})";
               return true;
            }

            if (constant.Value is int iv)
            {
               var formatted = iv.ToString(CultureInfo.InvariantCulture) + "m";
               defaultLiteral = formatted;
               defaultFlagValueExpr = $"FlagValue.FromDecimal({formatted})";
               return true;
            }

            if (constant.Value is long lv)
            {
               var formatted = lv.ToString(CultureInfo.InvariantCulture) + "m";
               defaultLiteral = formatted;
               defaultFlagValueExpr = $"FlagValue.FromDecimal({formatted})";
               return true;
            }

            if (constant.Value is double dv
               && !double.IsNaN(dv)
               && !double.IsInfinity(dv)
               && decimal.TryParse(dv.ToString("G15", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var converted))
            {
               var formatted = converted.ToString(CultureInfo.InvariantCulture) + "m";
               defaultLiteral = formatted;
               defaultFlagValueExpr = $"FlagValue.FromDecimal({formatted})";
               return true;
            }

            break;
         }

         case FlagValueTypeKind.String:
         {
            if (!hasExplicit)
            {
               defaultLiteral = "\"\"";
               defaultFlagValueExpr = "FlagValue.FromString(\"\")";
               return true;
            }

            if (constant.Value is string sv)
            {
               var escaped = EscapeStringLiteral(sv);
               defaultLiteral = escaped;
               defaultFlagValueExpr = $"FlagValue.FromString({escaped})";
               return true;
            }

            break;
         }

         case FlagValueTypeKind.Json:
         {
            if (!hasExplicit)
            {
               defaultLiteral = "\"{}\"";
               defaultFlagValueExpr = "FlagValue.FromJson(\"{}\")";
               return true;
            }

            if (constant.Value is string sv)
            {
               var escaped = EscapeStringLiteral(sv);
               defaultLiteral = escaped;
               defaultFlagValueExpr = $"FlagValue.FromJson({escaped})";
               return true;
            }

            break;
         }

         case FlagValueTypeKind.TimeSpan:
         {
            defaultIsStaticReadonly = true;

            if (!hasExplicit)
            {
               defaultLiteral = "TimeSpan.Zero";
               defaultFlagValueExpr = "FlagValue.FromTimeSpan(TimeSpan.Zero)";
               return true;
            }

            if (constant.Value is string sv
               && TimeSpan.TryParse(sv, CultureInfo.InvariantCulture, out var parsedTs))
            {
               var ticks = parsedTs.Ticks.ToString(CultureInfo.InvariantCulture) + "L";
               defaultLiteral = $"TimeSpan.FromTicks({ticks})";
               defaultFlagValueExpr = $"FlagValue.FromTimeSpan(TimeSpan.FromTicks({ticks}))";
               return true;
            }

            if (constant.Value is int msInt)
            {
               var ticks = TimeSpan.FromMilliseconds(msInt).Ticks.ToString(CultureInfo.InvariantCulture) + "L";
               defaultLiteral = $"TimeSpan.FromTicks({ticks})";
               defaultFlagValueExpr = $"FlagValue.FromTimeSpan(TimeSpan.FromTicks({ticks}))";
               return true;
            }

            if (constant.Value is long msLong
               && msLong >= (long)TimeSpan.MinValue.TotalMilliseconds
               && msLong <= (long)TimeSpan.MaxValue.TotalMilliseconds)
            {
               var ticks = TimeSpan.FromMilliseconds(msLong).Ticks.ToString(CultureInfo.InvariantCulture) + "L";
               defaultLiteral = $"TimeSpan.FromTicks({ticks})";
               defaultFlagValueExpr = $"FlagValue.FromTimeSpan(TimeSpan.FromTicks({ticks}))";
               return true;
            }

            break;
         }

         case FlagValueTypeKind.DateTimeOffset:
         {
            defaultIsStaticReadonly = true;

            if (!hasExplicit)
            {
               defaultLiteral = "DateTimeOffset.UnixEpoch";
               defaultFlagValueExpr = "FlagValue.FromDateTimeOffset(DateTimeOffset.UnixEpoch)";
               return true;
            }

            if (constant.Value is string sv
               && DateTimeOffset.TryParse(sv, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDto))
            {
               var ticks = parsedDto.UtcTicks.ToString(CultureInfo.InvariantCulture) + "L";
               defaultLiteral = $"new DateTimeOffset({ticks}, TimeSpan.Zero)";
               defaultFlagValueExpr = $"FlagValue.FromDateTimeOffset(new DateTimeOffset({ticks}, TimeSpan.Zero))";
               return true;
            }

            break;
         }

         case FlagValueTypeKind.Enum:
         {
            var typeName = returnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

            if (!hasExplicit)
            {
               var first = FindEnumMemberName(enumMembers, 0L, 0UL, isUnsigned: false);
               defaultLiteral = first is not null ? $"{typeName}.{first}" : $"({typeName})0";
               defaultFlagValueExpr = first is not null
                  ? $"FlagValue.FromString({EscapeStringLiteral(first)})"
                  : "FlagValue.FromInt64(0L)";

               return true;
            }

            if (constant.Type is not null
               && SymbolEqualityComparer.Default.Equals(constant.Type, returnType))
            {
               ExtractEnumConstant(constant.Value!, out var signedValue, out var unsignedValue, out var isUnsigned);
               var memberName = FindEnumMemberName(enumMembers, signedValue, unsignedValue, isUnsigned);

               defaultLiteral = memberName is not null
                  ? $"{typeName}.{memberName}"
                  : isUnsigned
                     ? $"({typeName}){unsignedValue.ToString(CultureInfo.InvariantCulture)}UL"
                     : $"({typeName}){signedValue.ToString(CultureInfo.InvariantCulture)}";

               defaultFlagValueExpr = memberName is not null
                  ? $"FlagValue.FromString({EscapeStringLiteral(memberName)})"
                  : $"FlagValue.FromInt64({signedValue.ToString(CultureInfo.InvariantCulture)}L)";

               return true;
            }

            break;
         }
      }

      defaultLiteral = string.Empty;
      defaultFlagValueExpr = string.Empty;
      return false;
   }

   private static void ExtractEnumConstant(
      object constantValue,
      out long signedValue,
      out ulong unsignedValue,
      out bool isUnsigned)
   {
      if (constantValue is ulong uv)
      {
         isUnsigned = true;
         unsignedValue = uv;
         signedValue = unchecked((long)uv);
         return;
      }

      isUnsigned = false;
      signedValue = Convert.ToInt64(constantValue, CultureInfo.InvariantCulture);
      unsignedValue = unchecked((ulong)signedValue);
   }

   private static bool IsValidBoundForType(FlagValueTypeKind kind, double bound)
   {
      if (double.IsNaN(bound) || double.IsInfinity(bound))
      {
         return false;
      }

      return kind switch
      {
         FlagValueTypeKind.Int32 => bound >= int.MinValue && bound <= int.MaxValue,
         FlagValueTypeKind.Int64 => bound >= long.MinValue && bound <= long.MaxValue,
         FlagValueTypeKind.Decimal => decimal.TryParse(
            bound.ToString("G15", CultureInfo.InvariantCulture),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out _),
         FlagValueTypeKind.TimeSpan => bound >= TimeSpan.MinValue.TotalMilliseconds
            && bound <= TimeSpan.MaxValue.TotalMilliseconds,
         _ => true
      };
   }

   private static string? FindEnumMemberName(
      EnumMemberSpec[] members,
      long signedValue,
      ulong unsignedValue,
      bool isUnsigned)
   {
      for (var i = 0; i < members.Length; i++)
      {
         var member = members[i];

         if (isUnsigned || member.IsUnsigned)
         {
            if (member.UnsignedValue == unsignedValue)
            {
               return member.Name;
            }
         }
         else if (member.SignedValue == signedValue)
         {
            return member.Name;
         }
      }

      return null;
   }

   private static string FormatDoubleLiteral(double value)
      => value.ToString("R", CultureInfo.InvariantCulture) + "d";

   internal static string EscapeStringLiteral(string value)
   {
      var sb = new StringBuilder(value.Length + 2);
      sb.Append('"');

      for (var i = 0; i < value.Length; i++)
      {
         var ch = value[i];

         switch (ch)
         {
            case '\\':
               sb.Append("\\\\");
               break;
            case '"':
               sb.Append("\\\"");
               break;
            case '\r':
               sb.Append("\\r");
               break;
            case '\n':
               sb.Append("\\n");
               break;
            case '\t':
               sb.Append("\\t");
               break;
            case '\0':
               sb.Append("\\0");
               break;
            case '\u0085':
               sb.Append("\\u0085");
               break;
            case '\u2028':
               sb.Append("\\u2028");
               break;
            case '\u2029':
               sb.Append("\\u2029");
               break;
            default:
               sb.Append(ch);
               break;
         }
      }

      sb.Append('"');
      return sb.ToString();
   }

   private static string FormatAccessibility(Accessibility accessibility)
      => accessibility switch
      {
         Accessibility.Public => "public",
         Accessibility.Internal => "internal",
         Accessibility.Protected => "protected",
         Accessibility.ProtectedOrInternal => "protected internal",
         Accessibility.ProtectedAndInternal => "private protected",
         Accessibility.Private => "private",
         _ => "internal"
      };

   private static string ResolveTypeKeyword(TypeDeclarationSyntax syntax)
      => syntax switch
      {
         RecordDeclarationSyntax r when r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) => "record struct",
         RecordDeclarationSyntax => "record",
         StructDeclarationSyntax => "struct",
         _ => "class"
      };

   private static string ResolveExtraModifiers(TypeDeclarationSyntax syntax)
   {
      if (HasModifier(syntax.Modifiers, SyntaxKind.SealedKeyword))
      {
         return "sealed ";
      }

      if (HasModifier(syntax.Modifiers, SyntaxKind.ReadOnlyKeyword))
      {
         return "readonly ";
      }

      return string.Empty;
   }

   private static bool HasExistingEvaluatorField(INamedTypeSymbol typeSymbol)
   {
      var members = typeSymbol.GetMembers("_evaluator");

      for (var i = 0; i < members.Length; i++)
      {
         if (members[i] is IFieldSymbol)
         {
            return true;
         }
      }

      return false;
   }

   private static string? FindPrimaryConstructorEvaluatorParameterName(
      TypeDeclarationSyntax typeSyntax,
      INamedTypeSymbol typeSymbol)
   {
      if (typeSyntax.ParameterList is null || typeSyntax.ParameterList.Parameters.Count != 1)
      {
         return null;
      }

      var paramName = typeSyntax.ParameterList.Parameters[0].Identifier.ValueText;
      var constructors = typeSymbol.InstanceConstructors;

      for (var i = 0; i < constructors.Length; i++)
      {
         var ctor = constructors[i];

         if (ctor.Parameters.Length == 1
            && string.Equals(ctor.Parameters[0].Name, paramName, StringComparison.Ordinal)
            && ctor.Parameters[0].Type is INamedTypeSymbol paramType
            && MatchesMetadataName(paramType, FlagEvaluatorMetadataName))
         {
            return paramName;
         }
      }

      return null;
   }

   private static bool HasExistingEvaluatorConstructor(INamedTypeSymbol typeSymbol)
   {
      var constructors = typeSymbol.InstanceConstructors;

      for (var i = 0; i < constructors.Length; i++)
      {
         var ctor = constructors[i];

         if (ctor.IsImplicitlyDeclared)
         {
            continue;
         }

         if (ctor.Parameters.Length == 1
            && ctor.Parameters[0].Type is INamedTypeSymbol paramType
            && MatchesMetadataName(paramType, FlagEvaluatorMetadataName))
         {
            return true;
         }
      }

      return false;
   }

   private static ContainingTypeSpec[] CollectContainingTypes(
      TypeDeclarationSyntax typeSyntax,
      INamedTypeSymbol typeSymbol,
      DiagnosticBuilder<FlagSetSpec> diagnostics)
   {
      var list = new List<ContainingTypeSpec>();
      var parentNode = typeSyntax.Parent;
      var parentSymbol = typeSymbol.ContainingType;

      while (parentNode is TypeDeclarationSyntax parentSyntax && parentSymbol is not null)
      {
         if (!HasModifier(parentSyntax.Modifiers, SyntaxKind.PartialKeyword))
         {
            diagnostics.Add(
               EnclosingTypeMustBePartialRule.Id,
               parentSyntax.Identifier.GetLocation(),
               parentSymbol.Name,
               typeSymbol.Name);
         }

         list.Add(new ContainingTypeSpec(
            Accessibility: FormatAccessibility(parentSymbol.DeclaredAccessibility),
            Modifiers: ResolveEnclosingModifiers(parentSyntax),
            TypeKeyword: ResolveTypeKeyword(parentSyntax),
            TypeName: parentSymbol.Name));

         parentNode = parentSyntax.Parent;
         parentSymbol = parentSymbol.ContainingType;
      }

      list.Reverse();
      return list.ToArray();
   }

   private static string ResolveEnclosingModifiers(TypeDeclarationSyntax syntax)
   {
      if (HasModifier(syntax.Modifiers, SyntaxKind.StaticKeyword))
      {
         return "static ";
      }

      return ResolveExtraModifiers(syntax);
   }

   private static string BuildHintName(string? ns, ContainingTypeSpec[] containingTypes, string typeName)
   {
      var sb = new StringBuilder();

      if (!string.IsNullOrEmpty(ns))
      {
         sb.Append(ns);
         sb.Append('.');
      }

      for (var i = 0; i < containingTypes.Length; i++)
      {
         sb.Append(containingTypes[i].TypeName);
         sb.Append('.');
      }

      sb.Append(typeName);
      sb.Append(".Flags.g.cs");

      return sb.ToString();
   }
}
