using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal sealed class RendererPerfReplayPrograms : IGpuShaderProgramSource
{
    internal static IGpuShaderProgramSource Source { get; } = new RendererPerfReplayPrograms();

    public GpuShaderProgram Get(string id, string variant = "")
    {
        var sprites = SpriteBatch.ShaderBundle.Value;
        return sprites.Programs.Any(program => StringComparer.Ordinal.Equals(program.Id, id))
            ? sprites.Get(id, variant)
            : Render3DShaderBundle.Source.Get(id, variant);
    }

    public GpuComputeProgram GetCompute(string id, string variant = "")
        => Render3DShaderBundle.Source.GetCompute(id, variant);
}
