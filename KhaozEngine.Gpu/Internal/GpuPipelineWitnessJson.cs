using System.Text.Json;
using System.Text.Json.Serialization;

namespace KhaozEngine.Gpu.Internal;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(GpuPipelineConstructionIdentity))]
internal sealed partial class GpuPipelineWitnessJson : JsonSerializerContext
{
    internal static byte[] Serialize(GpuPipelineConstructionIdentity witness)
        => JsonSerializer.SerializeToUtf8Bytes(witness, Default.GpuPipelineConstructionIdentity);
}
