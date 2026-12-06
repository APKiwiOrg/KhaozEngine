using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal sealed class RendererPerfReplayPrograms : IGpuShaderProgramSource
{
    internal static IGpuShaderProgramSource Source { get; } = new RendererPerfReplayPrograms();

    public GpuShaderProgram Get(string id, string variant = "") => BundleFor(id).Get(id, variant);
    public GpuComputeProgram GetCompute(string id, string variant = "") => BundleFor(id).GetCompute(id, variant);

    static IGpuShaderProgramSource BundleFor(string id)
    {
        var tool = RendererPerfToolPrograms.Bundle;
        if (tool.Programs.Any(program => StringComparer.Ordinal.Equals(program.Id, id))
            || tool.ComputePrograms.Any(program => StringComparer.Ordinal.Equals(program.Id, id))) return tool;

        var sprites = SpriteBatch.ShaderBundle.Value;
        return sprites.Programs.Any(program => StringComparer.Ordinal.Equals(program.Id, id))
            ? sprites
            : Render3DShaderBundle.Source;
    }
}
