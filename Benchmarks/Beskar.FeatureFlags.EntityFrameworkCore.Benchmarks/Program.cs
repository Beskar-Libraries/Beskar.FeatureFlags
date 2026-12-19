using BenchmarkDotNet.Running;
using Beskar.FeatureFlags.EntityFrameworkCore.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(EfCoreFeatureFlagsBenchmarks).Assembly).Run(args);
