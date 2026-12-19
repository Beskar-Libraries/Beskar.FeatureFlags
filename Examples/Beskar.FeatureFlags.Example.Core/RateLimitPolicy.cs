namespace Beskar.FeatureFlags.Example.Core;

public sealed record RateLimitPolicy(int RequestsPerSecond, string Algorithm);
