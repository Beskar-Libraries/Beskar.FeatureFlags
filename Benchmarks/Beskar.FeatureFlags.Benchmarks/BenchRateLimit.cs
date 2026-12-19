namespace Beskar.FeatureFlags.Benchmarks;

public sealed record BenchRateLimit(int RequestsPerSecond, string Strategy);
