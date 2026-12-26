using System;
using System.Threading;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal static class RendererSelection
{
    internal const RendererKind Default = RendererKind.Managed;

    [field: ThreadStatic]
    internal static RendererKind? DefaultForTests { get; set; }

    static int warnedInvalidEnvironment;
    static int warnedDeviceFallback;

    internal static RendererKind Resolve(IGpuDevice device, RendererKind? option)
        => ResolveRequest(device, ReadRequest(option));

    internal static RendererKind? ReadRequest(RendererKind? option)
    {
        if (option is RendererKind.Managed or RendererKind.Native) return option;
        if (option.HasValue)
            throw new ArgumentOutOfRangeException(nameof(option), option, "Choose the managed or native renderer.");

        string? value = Environment.GetEnvironmentVariable("KE_RENDERER");
        if (string.IsNullOrWhiteSpace(value)) return null;
        string name = value.Trim();
        if (name.Equals("managed", StringComparison.OrdinalIgnoreCase)) return RendererKind.Managed;
        if (name.Equals("native", StringComparison.OrdinalIgnoreCase)) return RendererKind.Native;

        if (Interlocked.Exchange(ref warnedInvalidEnvironment, 1) == 0)
            Log.For<Scene3D>().Warn($"Ignoring unrecognized KE_RENDERER value '{value}'. Choose managed or native.");
        return null;
    }

    internal static RendererKind ResolveRequest(IGpuDevice device, RendererKind? request)
    {
        if (request.HasValue) return request.Value;

        var selected = DefaultForTests ?? Default;
        if (selected == RendererKind.Native && device is not INativeGpuToken)
        {
            if (Interlocked.Exchange(ref warnedDeviceFallback, 1) == 0)
                Log.For<Scene3D>().Warn($"Using the managed renderer because {device.Backend} provides no native GPU token.");
            return RendererKind.Managed;
        }
        return selected;
    }

    internal static void RequireManagedForGoldenBake(RendererKind? renderer)
    {
        if (renderer == RendererKind.Native && Environment.GetEnvironmentVariable("KE_UPDATE_GOLDENS") == "1")
            throw new NativeRendererException(NativeRendererRefusal.GoldenBakeRequiresManaged,
                "Golden bakes require the managed renderer. Set KE_RENDERER=managed for a bake.");
    }
}
