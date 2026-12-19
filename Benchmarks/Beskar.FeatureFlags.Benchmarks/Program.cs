using BenchmarkDotNet.Running;
using Beskar.FeatureFlags.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(CoreFeatureFlagsBenchmarks).Assembly).Run(args);
