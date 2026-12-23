using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class WaterRenderer
{
    internal IGpuBuffer? SlotBuffer => _ubo;
    internal IGpuBuffer? QuadVertexBuffer => _flatVb;
    internal IGpuBuffer? GridVertexBuffer => _vb;
}
