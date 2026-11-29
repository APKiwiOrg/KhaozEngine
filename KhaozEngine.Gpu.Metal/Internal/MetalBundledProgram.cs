using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Metal.Internal;

/// <summary>The device-free half of loading a compiled program on Metal: its MSL stages, index table and shader set.</summary>
internal static class MetalBundledProgram
{
    /// <summary>The program's two MSL stages with the index table its bundled bindings give.</summary>
    internal static MetalMslProgram Msl(GpuShaderProgram program)
        => new(Stages(program), MetalShaderIndexTable.FromEntries(program.Bindings, program.Id));

    /// <summary>The runtime compile options a program's stages take, precise vertex math included.</summary>
    internal static GpuShaderCompileOptions Options(GpuShaderProgram program) => new(program.VertexPreciseMath);

    /// <summary>A shader set over compiled stages that keeps the program for pipeline creation's binding check.</summary>
    internal static MetalShaderSet ShaderSet(IDeviceLiveness liveness, MetalCompiledStage[] stages,
        MetalShaderIndexTable table, GpuShaderProgram program, GpuEffectiveDiagnosticConfiguration? effective)
    {
        GpuShaderCompileOptions options = Options(program);
        MetalMslStage[] msl = Stages(program);
        MetalShaderEvidence[] evidence =
        [
            MetalShaderEvidence.Bundled(msl[0], program, effective, options),
            MetalShaderEvidence.Bundled(msl[1], program, effective, options),
        ];
        return new MetalShaderSet(liveness, stages, table, evidence) { Program = program };
    }

    static MetalMslStage[] Stages(GpuShaderProgram program) =>
    [
        new MetalMslStage(MetalShaderStage.Vertex, program.Vertex.EntryPoint, program.Vertex.Msl),
        new MetalMslStage(MetalShaderStage.Fragment, program.Fragment.EntryPoint, program.Fragment.Msl),
    ];
}
