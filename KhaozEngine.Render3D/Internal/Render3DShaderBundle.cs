using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal static class Render3DShaderBundle
{
    static readonly Lazy<GpuShaderBundle> Bundle = new(() => GpuShaderBundle.FromAssembly(typeof(Render3DShaderBundle).Assembly));

    internal static IGpuShaderProgramSource Source => Bundle.Value;

    internal static GpuShaderProgram Get(string id, string variant = "") => Source.Get(id, variant);

    internal static GpuComputeProgram GetCompute(string id, string variant = "") => Source.GetCompute(id, variant);
}
