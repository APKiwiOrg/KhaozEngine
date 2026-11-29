using System;

namespace KhaozEngine.Gpu;

/// <summary>Looks up compiled shader programs by id and variant.</summary>
public interface IGpuShaderProgramSource
{
    /// <summary>The graphics program with this id and variant.</summary>
    GpuShaderProgram Get(string id, string variant = "");

    /// <summary>The compute program with this id and variant.</summary>
    GpuComputeProgram GetCompute(string id, string variant = "")
        => throw new NotSupportedException($"{GetType().Name} does not provide compiled compute programs.");
}
