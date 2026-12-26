using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class ModelRenderer
{
    internal IGpuBuffer WaterVolumeUploadBuffer => _waterVolumeBuffer;
}
