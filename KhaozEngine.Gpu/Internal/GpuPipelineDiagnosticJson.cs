using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KhaozEngine.Gpu.Internal;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(GpuPipelineConstructionIdentity))]
[JsonSerializable(typeof(GpuPipelineCompilerReport))]
internal sealed partial class GpuPipelineDiagnosticJson : JsonSerializerContext
{
    internal static byte[] SerializeWitness(GpuPipelineConstructionIdentity witness)
        => JsonSerializer.SerializeToUtf8Bytes(witness, Default.GpuPipelineConstructionIdentity);

    internal static GpuPipelineCompilerReport? DeserializeReport(ReadOnlySpan<byte> payload)
        => JsonSerializer.Deserialize(payload, Default.GpuPipelineCompilerReport);
}
