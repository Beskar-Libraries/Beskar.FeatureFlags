namespace Beskar.FeatureFlags.Tests.Fixtures;

public sealed record RateLimitConfig(int RequestsPerSecond, string Strategy);
