using System;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Metal.Internal;

internal static partial class MetalBundledProgram
{
    /// <summary>A shader set over compiled stages that keeps the program for pipeline creation's binding check.</summary>
    internal static MetalShaderSet ShaderSet(IDeviceLiveness liveness, MetalCompiledStage[] stages,
        MetalShaderIndexTable table, GpuShaderProgram program, GpuEffectiveDiagnosticConfiguration? effective)
        => new(liveness, stages, table, Evidence(program, effective)) { Program = program };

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
}
