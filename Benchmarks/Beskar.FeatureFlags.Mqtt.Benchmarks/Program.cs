using BenchmarkDotNet.Running;
using Beskar.FeatureFlags.Mqtt.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(MqttAndAuditBenchmarks).Assembly).Run(args);
