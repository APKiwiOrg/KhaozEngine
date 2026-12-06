using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The optional last opaque attachment. Its RGB is fog-transmitted indirect diffuse,
/// and its alpha marks opaque coverage even where the receiver has no ambient illumination.</summary>
internal static class AmbientDiffuseTarget
{
    internal const GpuPixelFormat Format = GpuPixelFormat.R16G16B16A16Float;

    internal static bool IsAttached(in GpuOutputDescription outputs) =>
        outputs.Colour.Length > 3 && outputs.Colour[^1] == Format;

}
