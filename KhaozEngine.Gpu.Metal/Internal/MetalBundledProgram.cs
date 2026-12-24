using System;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Metal.Internal;

/// <summary>Maps bundled programs to Metal source, argument indices and shader metadata.</summary>
internal static partial class MetalBundledProgram
{
    /// <summary>The program's two MSL stages with the index table its bundled bindings give.</summary>
    internal static MetalMslProgram Msl(GpuShaderProgram program)
        => new(Stages(program), MetalShaderIndexTable.FromEntries(program.Bindings, program.Id));

    /// <summary>The kernel's MSL and compute-only argument table.</summary>
    internal static MetalMslProgram Msl(GpuComputeProgram program)
        => new([Stage(program)], MetalShaderIndexTable.FromComputeEntries(program.Bindings, program.Id));

    /// <summary>The runtime compile options a program's stages take, precise vertex math included.</summary>
    internal static GpuShaderCompileOptions Options(GpuShaderProgram program) => new(program.VertexPreciseMath);

    /// <summary>The runtime compile options for the bundled compute stage.</summary>
    internal static GpuShaderCompileOptions Options(GpuComputeProgram program) => new(program.PreciseMath);

    internal static MetalShaderEvidence[] Evidence(GpuShaderProgram program, GpuEffectiveDiagnosticConfiguration? effective)
    {
        GpuShaderCompileOptions options = Options(program);
        MetalMslStage[] msl = Stages(program);
        return
        [
            MetalShaderEvidence.Bundled(msl[0], program, effective, options),
            MetalShaderEvidence.Bundled(msl[1], program, effective, options),
        ];
    }

    internal static MetalShaderEvidence Evidence(GpuComputeProgram program, GpuEffectiveDiagnosticConfiguration? effective,
        bool fastMathEnabled) => MetalShaderEvidence.Bundled(Stage(program), program, effective, fastMathEnabled);

    static MetalMslStage Stage(GpuComputeProgram program)
        => new(MetalShaderStage.Compute, program.Compute.EntryPoint, program.Compute.Msl);

    static MetalMslStage[] Stages(GpuShaderProgram program) =>
    [
        new MetalMslStage(MetalShaderStage.Vertex, program.Vertex.EntryPoint, program.Vertex.Msl),
        new MetalMslStage(MetalShaderStage.Fragment, program.Fragment.EntryPoint, program.Fragment.Msl),
    ];
}
