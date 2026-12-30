using System;
using System.Threading;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal static class RendererSelection
{
    internal const RendererKind Default = RendererKind.Native;

    static int warnedInvalidEnvironment;
    static int warnedDeviceFallback;

    internal static RendererKind Resolve(IGpuDevice device, RendererKind? option)
    {
        if ((option ?? ReadEnvironment()) is { } asked) return asked;
        if (device is INativeGpuToken) return Default;

        if (Interlocked.Exchange(ref warnedDeviceFallback, 1) == 0)
            Log.For<Scene3D>().Warn($"Using the managed renderer because {device.Backend} provides no native GPU token.");
        return RendererKind.Managed;
    }

    static RendererKind? ReadEnvironment()
    {
        string? value = Environment.GetEnvironmentVariable("KE_RENDERER");
        if (string.IsNullOrWhiteSpace(value)) return null;
        string name = value.Trim();
        if (name.Equals("managed", StringComparison.OrdinalIgnoreCase)) return RendererKind.Managed;
        if (name.Equals("native", StringComparison.OrdinalIgnoreCase)) return RendererKind.Native;

        if (Interlocked.Exchange(ref warnedInvalidEnvironment, 1) == 0)
            Log.For<Scene3D>().Warn($"Ignoring unrecognized KE_RENDERER value '{value}'. Choose managed or native.");
        return null;
    }
}
