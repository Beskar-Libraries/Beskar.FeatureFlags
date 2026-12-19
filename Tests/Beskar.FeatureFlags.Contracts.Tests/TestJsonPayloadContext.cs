using System.Text.Json.Serialization;

namespace Beskar.FeatureFlags.Contracts.Tests;

[JsonSerializable(typeof(TestJsonPayload))]
internal sealed partial class TestJsonPayloadContext : JsonSerializerContext
{
}
