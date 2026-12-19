using System.Text.Json.Serialization;

namespace Beskar.FeatureFlags.Example.Core;

[JsonSerializable(typeof(RateLimitPolicy))]
internal sealed partial class ExampleJsonContext : JsonSerializerContext
{
}
