using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal static class RendererPerfFixturePayloads
{
    internal static GpuShaderStageCode RetainedText(GpuShaderStageCode stage, string text)
        => new(stage.EntryPoint, stage.Spirv, text, stage.Hlsl);

    internal static GpuComputeProgram RetainedComputeText(string text)
    {
        var program = RendererPerfToolPrograms.Compute("grid-1");
        return new(program.Id, program.Variant, RetainedText(program.Compute, text), program.Bindings,
            program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ);
    }

    internal static GpuComputeProgram WithVariant(GpuComputeProgram program, string variant)
        => new(program.Id, variant, program.Compute, program.Bindings,
            program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ, program.PreciseMath);
}
