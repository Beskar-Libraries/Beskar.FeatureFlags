using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Beskar.FeatureFlags.Generator;

[Generator(LanguageNames.CSharp)]
public sealed partial class FlagsGenerator : IIncrementalGenerator
{
   internal const string GeneratorName = "Beskar.FeatureFlags.Generator";
   internal const string GeneratorVersion = "11.0.0";

   public void Initialize(IncrementalGeneratorInitializationContext context)
   {
      var flagSets = context.SyntaxProvider
         .ForAttributeWithMetadataName(
            FlagSetAttributeMetadataName,
            static (node, _) => node is TypeDeclarationSyntax,
            TransformFlagSet);

      context.RegisterSourceOutput(flagSets, RenderFlagSet);
   }
}
