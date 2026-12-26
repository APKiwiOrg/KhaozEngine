using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    // Only the native renderer holds the buffers of this mesh, and it never reaches a managed pass or UnloadMesh.
    internal MeshHandle PublishStagedMesh(in SceneUploadPublication source, NativeStagedMesh staged, in SurfaceMaps maps, long meshOrder)
    {
        GroundSlot? ground = source.Ground ? PublishStagedGround(staged) : null;
        MeshHandle published;
        try
        {
            published = PublishMesh(source, null!, null!, null!, null, null, alphaCutoff: source.AlphaCutoff,
                tileGroundMaterial: ground?.Index ?? -1, meshOrder: meshOrder,
                nativeUpload: new(default, null, source.IndexFormat, maps, NativeResourceGap.None, ground, Staged: staged));
        }
        catch
        {
            if (ground is { } slot)
            {
                _nativeRenderer!.Assets.RetireGround(slot, _retired);
                _freeUploadedGroundMaterials.Push(slot.Index);
            }
            throw;
        }
        return KeepPublished(published);
    }

    // Only the native renderer holds the plants and their anchor, and it makes the resting plants of the lamps itself.
    internal FoliageBatch PublishStagedFoliage(ScenePreparedFoliage prepared, NativeStagedFoliage staged)
    {
        RequireFoliageParts(prepared);
        var batch = new FoliageBatch(this, prepared.Layout!, []) { Pending = null, PreparedAnchor = prepared.Anchor, PacketKey = ++_foliageKeys };
        _foliageBatches.Add(batch);
        try { _nativeRenderer!.Assets.PublishFoliage(batch, staged); }
        catch
        {
            _foliageBatches.Remove(batch);
            throw;
        }
        return batch;
    }

    // The slot of the scene stays empty, as the one of a texture that only the native renderer holds.
    GroundSlot PublishStagedGround(NativeStagedMesh staged)
    {
        if (!_freeUploadedGroundMaterials.TryPop(out int index))
        {
            index = _tileGroundMaterials.Count;
            _tileGroundMaterials.Add(null);
        }
        var slot = new GroundSlot(index, Splat: false);
        try { _nativeRenderer!.Assets.PublishGround(slot, staged); }
        catch
        {
            _freeUploadedGroundMaterials.Push(index);
            throw;
        }
        return slot;
    }
}
