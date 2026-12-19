using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Generator.Tests.Fixtures;
using Beskar.FeatureFlags.Stores;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Beskar.FeatureFlags.Generator.Tests;

public sealed class FlagsGeneratorEdgeCaseTests
{
   [Test]
   public async Task NestedFlagSetStructFlagSetAndCustomConstructorWorkAtRuntime()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);

      var nested = NestedFlagHost.InnerFlags.Create(evaluator);
      await NestedFlagHost.InnerFlags.Catalog.SeedMissingDefaultsAsync(store);

      await Assert.That(NestedFlagHost.InnerFlags.Keys.IsBeta).IsEqualTo("nested.beta");
      await Assert.That(nested.IsBeta()).IsFalse();
      await Assert.That(nested.DelayFromIntMs()).IsEqualTo(TimeSpan.FromMilliseconds(2500));
      await Assert.That(nested.FeeFromDouble()).IsEqualTo(0.05m);
      await Assert.That(nested.Mode()).IsEqualTo(AliasEnum.Primary);

      await NestedFlagHost.InnerFlags.Ops.SetModeAsync(store, AliasEnum.Secondary);
      await Assert.That(nested.Mode()).IsEqualTo(AliasEnum.Secondary);

      var structSet = StructFlagSet.Create(evaluator);
      await StructFlagSet.Catalog.SeedMissingDefaultsAsync(store);

      await Assert.That(structSet.IsEnabled()).IsFalse();
      await Assert.That(structSet.Count()).IsEqualTo(0);

      await StructFlagSet.Ops.SetIsEnabledAsync(store, true);
      await StructFlagSet.Ops.SetCountAsync(store, 77);

      await Assert.That(structSet.IsEnabled()).IsTrue();
      await Assert.That(structSet.Count()).IsEqualTo(77);
   }

   [Test]
   public async Task OpsSetBooleanTrueAfterPartialRolloutEnablesOneHundredPercentOfSubjects()
   {
      var store = new InMemoryFlagStore();
      var flags = NestedFlagHost.InnerFlags.Create(new FlagEvaluator(store));

      await NestedFlagHost.InnerFlags.Catalog.SeedMissingDefaultsAsync(store);
      await NestedFlagHost.InnerFlags.Ops.RolloutIsBetaAsync(store, 10d);

      var hitsAt10 = 0;

      for (var i = 0; i < 200; i++)
      {
         if (flags.IsBeta(FlagContext.ForUser($"u-{i}")))
         {
            hitsAt10++;
         }
      }

      await Assert.That(hitsAt10).IsLessThan(60);

      await NestedFlagHost.InnerFlags.Ops.SetIsBetaAsync(store, true);

      var hitsAfterSet = 0;

      for (var i = 0; i < 200; i++)
      {
         if (flags.IsBeta(FlagContext.ForUser($"u-{i}")))
         {
            hitsAfterSet++;
         }
      }

      await Assert.That(hitsAfterSet).IsEqualTo(200);
   }

   [Test]
   public async Task ReportsBf0009WhenEnclosingTypeOfNestedFlagSetIsNotPartial()
   {
      var source = """
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         public static class NonPartialOuter
         {
            [FlagSet]
            public sealed partial class NestedBad
            {
               [FeatureFlag("ok")]
               public partial bool Enabled();
            }
         }
         """;

      var diagnostics = RunGenerator(source);

      await Assert.That(diagnostics.Any(static d => d.Id == "BF0009")).IsTrue();
   }

   [Test]
   public async Task ReportsBf0006ForStaticGenericRefAndMultiParameterMethods()
   {
      var source = """
         using Beskar.FeatureFlags.Contracts.Attributes;
         using Beskar.FeatureFlags.Contracts.Models;

         namespace Demo;

         [FlagSet]
         public sealed partial class BadSigFlags
         {
            [FeatureFlag("k1")]
            public static partial bool StaticMethod();

            [FeatureFlag("k2")]
            public partial bool GenericMethod<T>();

            [FeatureFlag("k3")]
            public partial bool RefParam(ref FlagContext ctx);

            [FeatureFlag("k4")]
            public partial bool TwoParams(FlagContext a, FlagContext b);
         }
         """;

      var diagnostics = RunGenerator(source);

      await Assert.That(diagnostics.Count(static d => d.Id == "BF0006")).IsEqualTo(4);
   }

   [Test]
   public async Task ReportsBf0005ForMismatchedDefaultsAcrossAllPrimitives()
   {
      var source = """
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         public enum SampleMode { A = 0, B = 1 }

         [FlagSet]
         public sealed partial class BadPrimitiveDefaults
         {
            [FeatureFlag("b", DefaultValue = 123)]
            public partial bool BadBool();

            [LiveConfig("l", DefaultValue = "bad")]
            public partial long BadLong();

            [LiveConfig("d", DefaultValue = true)]
            public partial double BadDouble();

            [LiveConfig("s", DefaultValue = 42)]
            public partial string BadString();

            [LiveConfig("e", DefaultValue = 1)]
            public partial SampleMode BadEnum();
         }
         """;

      var diagnostics = RunGenerator(source);

      await Assert.That(diagnostics.Count(static d => d.Id == "BF0005")).IsEqualTo(5);
   }

   [Test]
   public async Task PrimaryConstructorFlagSetAndUnsignedMaxEnumWorkAtRuntime()
   {
      var store = new InMemoryFlagStore();
      var evaluator = new FlagEvaluator(store);
      var flags = PrimaryConstructorFlagSet.Create(evaluator);

      await PrimaryConstructorFlagSet.Catalog.SeedMissingDefaultsAsync(store);

      await Assert.That(flags.IsEnabledByDefault()).IsTrue();
      await Assert.That(flags.Mask()).IsEqualTo(UnsignedFlagEnum.All);

      await PrimaryConstructorFlagSet.Ops.SetMaskAsync(store, UnsignedFlagEnum.HighBit);
      await Assert.That(flags.Mask()).IsEqualTo(UnsignedFlagEnum.HighBit);

      await PrimaryConstructorFlagSet.Ops.KillIsEnabledByDefaultAsync(store, active: true);
      await Assert.That(flags.IsEnabledByDefault()).IsFalse();
   }

   [Test]
   public async Task ReportsDiagnosticsForNonFiniteDefaultsAndOutOfRangeBounds()
   {
      var source = """
         using System;
         using Beskar.FeatureFlags.Contracts.Attributes;

         namespace Demo;

         [FlagSet]
         public sealed partial class NonFiniteFlags
         {
            [LiveConfig("inf-default", DefaultValue = double.PositiveInfinity)]
            public partial double InfDefault();

            [LiveConfig("nan-default", DefaultValue = double.NaN)]
            public partial double NanDefault();

            [LiveConfig("inf-bound", DefaultValue = 1.0, MaxValue = double.PositiveInfinity)]
            public partial double InfBound();

            [LiveConfig("huge-dec-bound", DefaultValue = 1, MaxValue = 1e50)]
            public partial decimal HugeDecimalBound();

            [LiveConfig("huge-ts-bound", DefaultValue = 100, MaxValue = 1e20)]
            public partial TimeSpan HugeTimeSpanBound();
         }
         """;

      var diagnostics = RunGenerator(source);

      await Assert.That(diagnostics.Count(static d => d.Id == "BF0005")).IsEqualTo(2);
      await Assert.That(diagnostics.Count(static d => d.Id == "BF0007")).IsEqualTo(3);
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
         "GeneratorEdgeTestAssembly",
         [syntaxTree],
         references,
         new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

      var generator = new FlagsGenerator();
      GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);
      driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var generatorDiagnostics);

      return generatorDiagnostics;
   }
}
