using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    ModelRenderer LoadModel => _model ??= new ModelRenderer(_gd,
        new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt, LoadColorFormat, GpuPixelFormat.R8G8B8A8UNorm,
            GpuPixelFormat.R32Float),
        _nativeShadowLayout.Resolution, _nativeShadowLayout.CascadeCount, _retired,
        atmosphere: null, materialAnisotropy: EffectiveMaterialAnisotropy);

    TargetOutlineRenderer LoadTargetOutlines => _targetOutlines ??= new(_gd, _targetOutput, _retired);

    WaterRenderer LoadWater => _water ??= CreateWaterRenderer(_gd,
        new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt, LoadColorFormat), LoadModel);

    GpuPixelFormat LoadColorFormat => Post.Hdr.Enabled ? GpuPixelFormat.R16G16B16A16Float : GpuPixelFormat.R8G8B8A8UNorm;
}
