using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal static class RendererSelection
{
    internal static RendererKind Resolve(RendererKind? option) => option switch
    {
        RendererKind.Managed => RendererKind.Managed,
        RendererKind.Native => RendererKind.Native,
        null => string.Equals(Environment.GetEnvironmentVariable("KE_RENDERER")?.Trim(), "native",
            StringComparison.OrdinalIgnoreCase) ? RendererKind.Native : RendererKind.Managed,
        _ => throw new ArgumentOutOfRangeException(nameof(option), option, "Choose the managed or native renderer."),
    };

    internal static void RequireManagedForGoldenBake(RendererKind? renderer)
    {
        if (renderer == RendererKind.Native && Environment.GetEnvironmentVariable("KE_UPDATE_GOLDENS") == "1")
            throw new NativeRendererException(NativeRendererRefusal.GoldenBakeRequiresManaged,
                "Golden bakes require the managed renderer.");
    }
}
