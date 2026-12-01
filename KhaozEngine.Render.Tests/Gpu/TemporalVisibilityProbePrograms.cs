using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalVisibilityProbePrograms
{
    static readonly Lazy<GpuShaderBundle> Bundle = new(() =>
        GpuShaderBundle.FromAssembly(typeof(TemporalVisibilityProbePrograms).Assembly));

    internal static GpuShaderProgram Program(string role, string variant = "") =>
        Bundle.Value.Get("temporalVisibilityProbe." + role, variant);
}
