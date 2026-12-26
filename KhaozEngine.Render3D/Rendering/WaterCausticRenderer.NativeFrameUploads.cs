using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class WaterCausticRenderer
{
    internal IGpuBuffer SlotUploadBuffer => _uniformBuffer;

    internal IGpuBuffer? InstanceUploadBuffer => _instanceBuffer;
}
