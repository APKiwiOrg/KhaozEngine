using System;

namespace KhaozEngine.Render3D.Internal;

internal sealed partial class NativeSceneAssets
{
    internal bool HasWaterDomain(MeshHandle mesh) => _meshes.TryGetValue(mesh, out var asset) && asset.WaterDomain;

    internal void LoadWaterDomain(MeshHandle mesh, ReadOnlySpan<byte> domain)
    {
        var asset = _meshes[mesh];
        WaterSurfaceDomain.Validate(domain);
        if (asset.WaterDomain) throw new InvalidOperationException("Water domain is already registered for this mesh.");
        // A mesh with an asset gap still queues its water surface so frame recording reports the gap.
        if (asset.Mesh != 0) renderer.AttachWaterDomain(asset.Mesh, domain);
        _meshes[mesh] = asset with { WaterDomain = true };
    }
}
