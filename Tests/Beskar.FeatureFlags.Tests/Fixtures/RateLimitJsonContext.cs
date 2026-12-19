using System.Text.Json.Serialization;

namespace Beskar.FeatureFlags.Tests.Fixtures;

[JsonSerializable(typeof(RateLimitConfig))]
internal sealed partial class RateLimitJsonContext : JsonSerializerContext
{
}
