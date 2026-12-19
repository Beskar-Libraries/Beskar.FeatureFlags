using Beskar.FeatureFlags.Contracts.Attributes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Beskar.FeatureFlags.Generator.Tests;

public sealed class FlagsGeneratorDiagnosticsTests
{
   [Test]
   public async Task ReportsBf0001WhenFlagSetIsNotPartial()
   {
      var source = """
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         public sealed class NonPartialFlags
         {
         }
         """;

      var diagnostics = RunGenerator(source);

      await Assert.That(diagnostics.Any(static d => d.Id == "BF0001")).IsTrue();
   }

   [Test]
   public async Task ReportsBf0002ForDuplicateFlagKey()
   {
      var source = """
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet(Prefix = "app")]
         public sealed partial class DupFlags
         {
            [FeatureFlag("same")]
            public partial bool First();

            [FeatureFlag("same")]
            public partial bool Second();
         }
         """;

      var diagnostics = RunGenerator(source);

      await Assert.That(diagnostics.Any(static d => d.Id == "BF0002")).IsTrue();
   }

   [Test]
   public async Task ReportsBf0003ForInvalidFlagKeyCharacters()
   {
      var source = """
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         public sealed partial class BadKeyFlags
         {
            [FeatureFlag("has space!")]
            public partial bool Broken();
         }
         """;

      var diagnostics = RunGenerator(source);

      await Assert.That(diagnostics.Any(static d => d.Id == "BF0003")).IsTrue();
   }

   [Test]
   public async Task ReportsBf0004ForUnsupportedReturnType()
   {
      var source = """
         using System;
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         public sealed partial class BadTypeFlags
         {
            [LiveConfig("guid-val")]
            public partial Guid SomeId();
         }
         """;

      var diagnostics = RunGenerator(source);

      await Assert.That(diagnostics.Any(static d => d.Id == "BF0004")).IsTrue();
   }

   [Test]
   public async Task ReportsBf0005ForInvalidDefaultValuesAcrossTypes()
   {
      var source = """
         using System;
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         public sealed partial class BadDefaultFlags
         {
            [LiveConfig("bad-dec", DefaultValue = "not-a-decimal")]
            public partial decimal BadDec();

            [LiveConfig("bad-ts", DefaultValue = "not-a-timespan")]
            public partial TimeSpan BadTs();

            [LiveConfig("bad-dto", DefaultValue = "not-a-date")]
            public partial DateTimeOffset BadDto();
         }
         """;

      var diagnostics = RunGenerator(source);

      await Assert.That(diagnostics.Count(static d => d.Id == "BF0005")).IsEqualTo(3);
   }

   [Test]
   public async Task ReportsBf0006Bf0007AndBf0008ForSignatureBoundsAndConflict()
   {
      var source = """
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         public sealed partial class EdgeFlags
         {
            [FeatureFlag("bad-sig")]
            public partial bool BadSig(string wrongParam);

            [LiveConfig("bad-bounds", MinValue = 100, MaxValue = 10)]
            public partial int BadBounds();

            [FeatureFlag("conflict")]
            [LiveConfig("conflict")]
            public partial bool Conflict();
         }
         """;

      var diagnostics = RunGenerator(source);

      await Assert.That(diagnostics.Any(static d => d.Id == "BF0006")).IsTrue();
      await Assert.That(diagnostics.Any(static d => d.Id == "BF0007")).IsTrue();
      await Assert.That(diagnostics.Any(static d => d.Id == "BF0008")).IsTrue();
   }

   private static IReadOnlyList<Diagnostic> RunGenerator(string source)
   {
      var syntaxTree = CSharpSyntaxTree.ParseText(source);
      var references = new List<MetadataReference>
      {
         MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
         MetadataReference.CreateFromFile(typeof(FlagSetAttribute).Assembly.Location),
         MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location)
      };

      var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
      var runtimeDll = Path.Combine(runtimeDir, "System.Runtime.dll");

      if (File.Exists(runtimeDll))
      {
         references.Add(MetadataReference.CreateFromFile(runtimeDll));
      }

      var compilation = CSharpCompilation.Create(
         "GeneratorDiagnosticsTestAssembly",
         [syntaxTree],
         references,
         new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

      var generator = new FlagsGenerator();
      GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);
      driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var generatorDiagnostics);

      return generatorDiagnostics;
   }
}
