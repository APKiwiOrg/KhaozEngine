using System;
using System.IO;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal static class RendererPerfToolPrograms
{
    static readonly Lazy<GpuShaderBundle> Programs = new(() => GpuShaderBundle.FromAssembly(typeof(RendererPerfToolPrograms).Assembly));

    internal static GpuShaderBundle Bundle => Programs.Value;
    internal static GpuComputeProgram Compute(string variant) => Bundle.GetCompute("perf.fixture-compute", variant);
    internal static GpuShaderProgram Graphics(string variant = "") => Bundle.Get("perf.fixture-graphics", variant);

    internal static Stream OpenResource(string name)
        => typeof(RendererPerfToolPrograms).Assembly.GetManifestResourceStream(typeof(RendererPerfToolPrograms).Namespace + "." + name)
            ?? throw new InvalidOperationException("Missing embedded renderer performance resource " + name);
}
