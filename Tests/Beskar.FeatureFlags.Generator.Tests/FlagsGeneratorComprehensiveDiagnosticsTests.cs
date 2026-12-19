using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Beskar.FeatureFlags.Generator.Tests;

public sealed class FlagsGeneratorComprehensiveDiagnosticsTests
{
   [Test]
   [Arguments("public sealed class NonPartialClass")]
   [Arguments("public struct NonPartialStruct")]
   [Arguments("public record NonPartialRecord")]
   [Arguments("public record struct NonPartialRecordStruct")]
   public async Task ReportsBf0001AcrossAllNonPartialContainerKinds(string declaration)
   {
      var source = $$"""
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         {{declaration}}
         {
         }
         """;

      var (genDiags, _) = RunGeneratorWithCompilation(source);
      await Assert.That(genDiags.Any(static d => d.Id == "BF0001")).IsTrue();
   }

   [Test]
   [Arguments("")]
   [Arguments("   ")]
   [Arguments("has space")]
   [Arguments("bad!key")]
   [Arguments("bad@key")]
   [Arguments("bad#key")]
   [Arguments("bad$key")]
   [Arguments("bad%key")]
   [Arguments("bad^key")]
   [Arguments("bad&key")]
   [Arguments("bad*key")]
   [Arguments("bad(key)")]
   [Arguments("bad+key")]
   [Arguments("bad=key")]
   [Arguments("bad?key")]
   [Arguments("bad\\key")]
   [Arguments("bad,key")]
   [Arguments("bad;key")]
   [Arguments("ümlaut.key")]
   [Arguments("rocket.🚀")]
   public async Task ReportsBf0003ForInvalidFlagKeys(string badKey)
   {
      var escaped = SymbolDisplay.FormatLiteral(badKey, quote: true);
      var source = $$"""
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         public sealed partial class KeyCheckFlags
         {
            [FeatureFlag({{escaped}})]
            public partial bool Check();
         }
         """;

      var (genDiags, _) = RunGeneratorWithCompilation(source);
      await Assert.That(genDiags.Any(static d => d.Id == "BF0003")).IsTrue();
   }

   [Test]
   [Arguments("simple")]
   [Arguments("checkout.express-pay")]
   [Arguments("v2_flag:tenant/sub")]
   [Arguments("A.B-C_D:E/9")]
   [Arguments("123.456")]
   public async Task AcceptsValidFlagKeysAndCompilesWithoutErrors(string validKey)
   {
      var escaped = SymbolDisplay.FormatLiteral(validKey, quote: true);
      var source = $$"""
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         public sealed partial class ValidKeyFlags
         {
            [FeatureFlag({{escaped}})]
            public partial bool Check();
         }
         """;

      var (genDiags, compileDiags) = RunGeneratorWithCompilation(source);

      await Assert.That(genDiags.Count).IsEqualTo(0);
      await Assert.That(compileDiags.Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
   }

   [Test]
   [Arguments("Guid")]
   [Arguments("byte")]
   [Arguments("sbyte")]
   [Arguments("short")]
   [Arguments("ushort")]
   [Arguments("uint")]
   [Arguments("ulong")]
   [Arguments("float")]
   [Arguments("char")]
   [Arguments("DateTime")]
   [Arguments("Uri")]
   [Arguments("object")]
   [Arguments("bool?")]
   [Arguments("int?")]
   [Arguments("decimal?")]
   public async Task ReportsBf0004ForUnsupportedReturnTypes(string returnType)
   {
      var source = $$"""
         using System;
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         public sealed partial class UnsupportedTypeFlags
         {
            [LiveConfig("bad-type")]
            public partial {{returnType}} Value();
         }
         """;

      var (genDiags, _) = RunGeneratorWithCompilation(source);
      await Assert.That(genDiags.Any(static d => d.Id == "BF0004")).IsTrue();
   }

   [Test]
   [Arguments("bool", "\"true\"")]
   [Arguments("bool", "1")]
   [Arguments("int", "1.5")]
   [Arguments("int", "\"42\"")]
   [Arguments("int", "10L")]
   [Arguments("long", "1.5")]
   [Arguments("long", "true")]
   [Arguments("double", "\"1.5\"")]
   [Arguments("double", "double.NaN")]
   [Arguments("double", "double.PositiveInfinity")]
   [Arguments("double", "double.NegativeInfinity")]
   [Arguments("decimal", "true")]
   [Arguments("decimal", "\"bad-dec\"")]
   [Arguments("decimal", "double.NaN")]
   [Arguments("decimal", "double.PositiveInfinity")]
   [Arguments("string", "99")]
   [Arguments("string", "false")]
   [Arguments("TimeSpan", "true")]
   [Arguments("TimeSpan", "\"not-ts\"")]
   [Arguments("TimeSpan", "long.MaxValue")]
   [Arguments("DateTimeOffset", "123")]
   [Arguments("DateTimeOffset", "\"not-date\"")]
   public async Task ReportsBf0005ForIncompatibleOrNonFiniteDefaults(string returnType, string defaultExpr)
   {
      var source = $$"""
         using System;
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         public sealed partial class BadDefaultFlags
         {
            [LiveConfig("bad-default", DefaultValue = {{defaultExpr}})]
            public partial {{returnType}} Value();
         }
         """;

      var (genDiags, _) = RunGeneratorWithCompilation(source);
      await Assert.That(genDiags.Any(static d => d.Id == "BF0005")).IsTrue();
   }

   [Test]
   [Arguments("int", "MinValue = 10, MaxValue = 5")]
   [Arguments("int", "MaxValue = 1e15")]
   [Arguments("int", "MinValue = -1e15")]
   [Arguments("long", "MaxValue = 1e30")]
   [Arguments("double", "MinValue = double.NegativeInfinity")]
   [Arguments("double", "MaxValue = double.PositiveInfinity")]
   [Arguments("decimal", "MaxValue = 1e50")]
   [Arguments("TimeSpan", "MaxValue = 1e20")]
   [Arguments("TimeSpan", "MinValue = -1e20")]
   public async Task ReportsBf0007ForInvalidOrOutOfRangeBounds(string returnType, string boundsArgs)
   {
      var source = $$"""
         using System;
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         public sealed partial class BadBoundsFlags
         {
            [LiveConfig("bad-bounds", {{boundsArgs}})]
            public partial {{returnType}} Value();
         }
         """;

      var (genDiags, _) = RunGeneratorWithCompilation(source);
      await Assert.That(genDiags.Any(static d => d.Id == "BF0007")).IsTrue();
   }

   [Test]
   [Arguments("sbyte", "Neg = -1, Zero = 0, Pos = 1")]
   [Arguments("byte", "Zero = 0, Max = 255")]
   [Arguments("short", "Min = -32768, Max = 32767")]
   [Arguments("ushort", "Zero = 0, Max = 65535")]
   [Arguments("int", "First = 1, Second = 2")]
   [Arguments("uint", "Zero = 0U, Big = 4000000000U")]
   [Arguments("long", "Neg = -9000000000L, Pos = 9000000000L")]
   [Arguments("ulong", "Zero = 0UL, High = 9223372036854775808UL, Max = ulong.MaxValue")]
   public async Task GeneratesCleanCompilableCodeForAllEnumUnderlyingTypes(string underlyingType, string members)
   {
      var source = $$"""
         using Beskar.FeatureFlags.Contracts.Attributes;
         using Beskar.FeatureFlags.Contracts.Models;

         namespace Demo;

         public enum TestEnum : {{underlyingType}}
         {
            {{members}}
         }

         [FlagSet]
         public sealed partial class EnumFlags
         {
            [LiveConfig("enum-val")]
            public partial TestEnum Mode(FlagContext? ctx = null);
         }
         """;

      var (genDiags, compileDiags) = RunGeneratorWithCompilation(source);

      await Assert.That(genDiags.Count).IsEqualTo(0);
      await Assert.That(compileDiags.Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
   }

   [Test]
   public async Task CompilesGlobalNamespaceDeepNestingRecordStructAndControlCharEscapes()
   {
      var source = """
         using Beskar.FeatureFlags.Contracts.Attributes;
         using Beskar.FeatureFlags.Contracts.Models;

         [FlagSet]
         public sealed partial class GlobalNamespaceFlags
         {
            [LiveConfig("ctrl-chars", DefaultValue = "a\0b\u0085c\u2028d\u2029e", Description = "x\u2028y")]
            public partial string ControlText();
         }

         namespace Deep.Nesting
         {
            public static partial class Level1
            {
               public partial class Level2
               {
                  [FlagSet(Prefix = "deep")]
                  public partial record struct Level3Flags
                  {
                     [FeatureFlag("ok", DefaultValue = true)]
                     public partial bool IsOk(FlagContext? context = null);
                  }
               }
            }
         }
         """;

      var (genDiags, compileDiags) = RunGeneratorWithCompilation(source);

      await Assert.That(genDiags.Count).IsEqualTo(0);
      await Assert.That(compileDiags.Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
   }

   [Test]
   public async Task ReportsBf0002AcrossFeatureFlagAndLiveConfigWithSameResolvedKey()
   {
      var source = """
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet(Prefix = "app")]
         public sealed partial class MixedDupFlags
         {
            [FeatureFlag("shared")]
            public partial bool FlagA();

            [LiveConfig("shared")]
            public partial int FlagB();
         }
         """;

      var (genDiags, _) = RunGeneratorWithCompilation(source);
      await Assert.That(genDiags.Any(static d => d.Id == "BF0002")).IsTrue();
   }

   [Test]
   public async Task ReportsBf0006ForVoidOutInAndNonPartialMethod()
   {
      var source = """
         using Beskar.FeatureFlags.Contracts.Attributes;
         using Beskar.FeatureFlags.Contracts.Models;

         namespace Demo;

         [FlagSet]
         public sealed partial class InvalidMethods
         {
            [FeatureFlag("k1")]
            public partial void VoidReturn();

            [FeatureFlag("k2")]
            public partial bool OutParam(out FlagContext ctx);

            [FeatureFlag("k3")]
            public partial bool InParam(in FlagContext ctx);

            [FeatureFlag("k4")]
            public bool NonPartialMethod() => false;
         }
         """;

      var (genDiags, _) = RunGeneratorWithCompilation(source);
      await Assert.That(genDiags.Count(static d => d.Id == "BF0006")).IsEqualTo(4);
   }

   [Test]
   public async Task IncrementalPipelineCachesSpecAcrossUnrelatedSyntaxEdits()
   {
      var flagSource = """
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet(Prefix = "inc")]
         public sealed partial class CachedFlags
         {
            [FeatureFlag("alpha", DefaultValue = true)]
            public partial bool Alpha();
         }
         """;

      var tree1 = CSharpSyntaxTree.ParseText(flagSource);
      var unrelated1 = CSharpSyntaxTree.ParseText("namespace Other { public static class Helper { public static int X => 1; } }");
      var unrelated2 = CSharpSyntaxTree.ParseText("namespace Other { public static class Helper { public static int X => 2; } }");

      var compilation1 = CreateCompilation([tree1, unrelated1]);
      var generator = new FlagsGenerator();

      GeneratorDriver driver = CSharpGeneratorDriver.Create(
         [generator.AsSourceGenerator()],
         driverOptions: new GeneratorDriverOptions(default, trackIncrementalGeneratorSteps: true));

      driver = driver.RunGenerators(compilation1);
      var compilation2 = compilation1.ReplaceSyntaxTree(unrelated1, unrelated2);
      driver = driver.RunGenerators(compilation2);

      var runResult = driver.GetRunResult().Results[0];
      var outputStep = runResult.TrackedOutputSteps.SelectMany(static kv => kv.Value).ToList();

      await Assert.That(outputStep.Count).IsGreaterThan(0);
      await Assert.That(outputStep.All(static s => s.Outputs.All(static o => o.Reason == IncrementalStepRunReason.Cached))).IsTrue();
   }

   private static CSharpCompilation CreateCompilation(IEnumerable<SyntaxTree> trees)
   {
      var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
      var references = new List<MetadataReference>
      {
         MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
         MetadataReference.CreateFromFile(typeof(FlagSetAttribute).Assembly.Location),
         MetadataReference.CreateFromFile(typeof(IFlagEvaluator).Assembly.Location),
         MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location)
      };

      string[] runtimeAssemblies =
      [
         "System.Runtime.dll",
         "System.Collections.dll",
         "netstandard.dll"
      ];

      for (var i = 0; i < runtimeAssemblies.Length; i++)
      {
         var path = Path.Combine(runtimeDir, runtimeAssemblies[i]);

         if (File.Exists(path))
         {
            references.Add(MetadataReference.CreateFromFile(path));
         }
      }

      return CSharpCompilation.Create(
         "GeneratorComprehensiveTestAssembly",
         trees,
         references,
         new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
   }

   private static (IReadOnlyList<Diagnostic> GeneratorDiagnostics, IReadOnlyList<Diagnostic> CompileDiagnostics) RunGeneratorWithCompilation(string source)
   {
      var compilation = CreateCompilation([CSharpSyntaxTree.ParseText(source)]);
      var generator = new FlagsGenerator();
      GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);
      driver.RunGeneratorsAndUpdateCompilation(compilation, out var updatedCompilation, out var generatorDiagnostics);

      return (generatorDiagnostics, updatedCompilation.GetDiagnostics());
   }
}
