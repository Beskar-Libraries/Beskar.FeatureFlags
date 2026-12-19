using System.Text.Json.Serialization;

namespace Beskar.FeatureFlags.Benchmarks;

[JsonSerializable(typeof(BenchRateLimit))]
internal sealed partial class BenchJsonContext : JsonSerializerContext
{
}
