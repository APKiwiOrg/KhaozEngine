using System;

namespace KhaozEngine.Render3D.Internal;

internal sealed partial class NativeSceneAssets
{
    internal bool HasWaterDomain(MeshHandle mesh) => _meshes.TryGetValue(mesh, out var asset) && asset.WaterDomain;

    /// <summary>Gives a mesh its water domain, or returns false for a mesh this renderer does not hold.</summary>
    internal bool TryLoadWaterDomain(MeshHandle mesh, ReadOnlySpan<byte> domain)
    {
        if (!_meshes.TryGetValue(mesh, out var asset) || asset.Mesh == 0) return false;
        WaterSurfaceDomain.Validate(domain);
        if (asset.WaterDomain) throw new InvalidOperationException("Water domain is already registered for this mesh.");
        renderer.AttachWaterDomain(asset.Mesh, domain);
        _meshes[mesh] = asset with { WaterDomain = true };
        return true;
    }
}
