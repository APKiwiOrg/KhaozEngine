using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class SilhouetteRenderer
{
    internal IGpuBuffer? SlotUploadBuffer => _ubo;
}
