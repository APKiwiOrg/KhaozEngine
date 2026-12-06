using System;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Metal.Internal;

/// <summary>Maps bundled programs to Metal source, argument indices and shader metadata.</summary>
internal static class MetalBundledProgram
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

    /// <summary>A shader set over compiled stages that keeps the program for pipeline creation's binding check.</summary>
    internal static MetalShaderSet ShaderSet(IDeviceLiveness liveness, MetalCompiledStage[] stages,
        MetalShaderIndexTable table, GpuShaderProgram program, GpuEffectiveDiagnosticConfiguration? effective)
        => new(liveness, stages, table, Evidence(program, effective)) { Program = program };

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

    /// <summary>Wrap the compiled kernel with its bundled bindings, workgroup dimensions and source identity.</summary>
    internal static MetalComputeShader ComputeShader(IDeviceLiveness liveness, MetalCompiledStage stage,
        MetalShaderIndexTable table, GpuComputeProgram program, GpuEffectiveDiagnosticConfiguration? effective)
    {
        bool fastMathEnabled = stage.NativeFastMathEnabled
            ?? throw new InvalidOperationException("Bundled compute requires the native Metal fast math option to be recorded.");
        var evidence = Evidence(program, effective, fastMathEnabled);
        return new MetalComputeShader(liveness, stage, table, program.ThreadGroupSizeX, program.ThreadGroupSizeY,
            program.ThreadGroupSizeZ, evidence) { Program = program };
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
