using System;
using System.Collections.Generic;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

/// <summary>Foliage sorted and packed away from the scene, ready to become a batch without further work.</summary>
internal sealed record FoliageProduct(FoliagePatchLayout Layout, ModelRenderer.FoliageInstanceData[] Packed);

/// <summary>What a foliage layout needs from a scene, copied so that any thread can build one.</summary>
internal sealed class FoliageMeshSnapshot
{
    readonly Dictionary<(int, int), FoliageMeshFacts> _meshes;

    internal FoliageMeshSnapshot(Dictionary<(int, int), FoliageMeshFacts> meshes) => _meshes = meshes;

    internal FoliageProduct Build(ReadOnlySpan<FoliageInstance> instances)
    {
        FoliagePatchLayout layout = FoliagePatchLayout.BuildPacked(instances,
            mesh => _meshes.GetValueOrDefault((mesh.Index, mesh.Generation)), out var packed);
        return new FoliageProduct(layout, packed);
    }
}

public sealed partial class Scene3D
{
    internal FoliageMeshSnapshot CaptureFoliageMeshes(IEnumerable<MeshHandle> meshes)
    {
        ObjectDisposedException.ThrowIf(_foliageDisposed, this);
        var facts = new Dictionary<(int, int), FoliageMeshFacts>();
        foreach (MeshHandle mesh in meshes) facts[(mesh.Index, mesh.Generation)] = FoliageMesh(mesh);
        return new FoliageMeshSnapshot(facts);
    }

    /// <summary>The batch of a finished product, or null when a mesh it draws was unloaded since the capture.</summary>
    internal FoliageBatch? TryCreateFoliageBatch(FoliageProduct product)
    {
        ObjectDisposedException.ThrowIf(_foliageDisposed, this);
        foreach (FoliagePatch patch in product.Layout.Patches)
            if (!_slots.IsValid(patch.Mesh.Index, patch.Mesh.Generation)) return null;
        var batch = new FoliageBatch(this, product.Layout, product.Packed) { PacketKey = ++_foliageKeys };
        _foliageBatches.Add(batch);
        return batch;
    }
}
