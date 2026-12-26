using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly Stack<int> _freeUploadedGroundMaterials = new();

    internal long ReserveMeshOrder() => _slots.ReserveAllocationOrder();

    // The textures are the scene's resident ones, borrowed for the sets, and the upload holds their references. A
    // glow's parameter block is the upload's own.
    internal MeshHandle PublishUploadedMesh(SceneUploadPublication source, IGpuBuffer vertices, IGpuBuffer normals, IGpuBuffer indices,
        IGpuTexture? albedo, IGpuTexture? normal, IGpuTexture? roughness, IGpuTexture? emissive, IGpuBuffer? materialParams,
        IGpuTexture? groundAlbedo, IGpuBuffer? groundParams,
        List<IDisposable> owned, long meshOrder)
    {
        IGpuResourceSet? material = null, outline = null, cutout = null;
        int tileGround = -1;
        float alphaCutoff = source.AlphaCutoff;
        if (source.Ground)
        {
            var handle = LoadTileGroundMaterial(groundAlbedo!, groundParams!, source.Sampler, owned, reusableSlot: true);
            tileGround = handle.ListIndex;
        }
        else
        {
            if (albedo is not null || normal is not null || roughness is not null || emissive is not null || materialParams is not null)
            { material = _model.CreateMaterialSet(albedo, normal, roughness, emissive, materialParams); owned.Add(material); }
            if (albedo is not null)
            { outline = _targetOutlines.CreateMaterialSet(albedo); owned.Add(outline); }
            if (albedo is not null && alphaCutoff > 0)
            { cutout = _model.ShadowMap.CreateCutoutMaterialSet(albedo); owned.Add(cutout); }
        }
        var published = PublishMesh(source, vertices, normals, indices, material, outline, alphaCutoff: alphaCutoff,
            tileGroundMaterial: tileGround, shadowCutout: cutout, meshOrder: meshOrder);
        return KeepPublished(published);
    }

    MeshHandle KeepPublished(MeshHandle published)
    {
        try { _publishedResourceMeshes.Add(published); return published; }
        catch { DetachUploadedResource(published, null); throw; }
    }
    MeshHandle PublishMesh(GltfMesh source, IGpuBuffer? vertices, IGpuBuffer? normals, IGpuBuffer? indices,
        IGpuResourceSet? material, IGpuResourceSet? outline, int splatMaterial = -1, float alphaCutoff = 0,
        int tileGroundMaterial = -1, IGpuResourceSet? shadowCutout = null, long meshOrder = 0,
        TileGroundProgram tileGroundProgram = TileGroundProgram.Plain,
        NativeSceneAssets.MeshUpload nativeUpload = default)
        => PublishMesh(SceneUploadPublication.From(source), vertices, normals, indices, material, outline,
            splatMaterial, alphaCutoff, tileGroundMaterial, shadowCutout, meshOrder, tileGroundProgram, nativeUpload);

    MeshHandle PublishMesh(SceneUploadPublication source, IGpuBuffer? vertices, IGpuBuffer? normals, IGpuBuffer? indices,
        IGpuResourceSet? material, IGpuResourceSet? outline, int splatMaterial = -1, float alphaCutoff = 0,
        int tileGroundMaterial = -1, IGpuResourceSet? shadowCutout = null, long meshOrder = 0,
        TileGroundProgram tileGroundProgram = TileGroundProgram.Plain,
        NativeSceneAssets.MeshUpload nativeUpload = default)
    {
        ArgumentNullException.ThrowIfNull(source.Coverage);
        int previousSlotCount = _slots.SlotCount;
        int index = _slots.Alloc(out int generation, meshOrder);
        bool extended = _nativeRenderer is null
            ? _model.UsesExtendedMaterial(material)
            : nativeUpload.Gap == NativeResourceGap.None && nativeUpload.Ground is null &&
              NativeSceneAssets.UsesExtendedMaterial(nativeUpload.Maps);
        var mesh = new Mesh(vertices, normals, indices, source.IndexCount, source.IndexFormat, source.Bounds,
            material, outline, splatMaterial, alphaCutoff, tileGroundMaterial, shadowCutout,
            source.OpaqueFoliage && material is null && (_nativeRenderer is null || !nativeUpload.BindsMaterial) && alphaCutoff == 0f,
            tileGroundProgram, extended);
        try
        {
            _coverageUploads.Add((index, generation), source.Coverage);
            if (index < _meshes.Count) _meshes[index] = mesh;
            else _meshes.Add(mesh);
            var handle = new MeshHandle(index, generation);
            _nativeRenderer?.Assets.Publish(handle, in nativeUpload, alphaCutoff, _retired);
            return handle;
        }
        catch
        {
            _coverageUploads.Remove((index, generation));
            if (index < _meshes.Count) _meshes[index] = null;
            if (_nativeRenderer is null) _slots.Free(index, generation);
            else _slots.CancelUnpublished(index, previousSlotCount);
            throw;
        }
    }
    internal void PublishWaterDomain(MeshHandle mesh, IGpuBuffer clip)
    {
        _managedWaterDomains.EnsureCapacity(_managedWaterDomains.Count + 1);
        _water.RegisterPublishedDomain(mesh, clip);
        _managedWaterDomains.Add(mesh);
    }
    internal void DetachUploadedResource(MeshHandle mesh, FoliageBatch? foliage)
    {
        if (mesh.Generation > 0 && _slots.IsValid(mesh.Index, mesh.Generation))
        {
            var value = _meshes[mesh.Index]!.Value;
            _nativeRenderer?.Assets.UnpublishMesh(mesh);
            _publishedResourceMeshes.Remove(mesh);
            _slots.Free(mesh.Index, mesh.Generation);
            _nativeRenderer?.Assets.RetireMesh(mesh, _retired);
            _coverageUploads.Remove((mesh.Index, mesh.Generation));
            ForgetWaterAndInteriorRelevance(mesh); _silhouetteRelevance.Forget(mesh);
            if (value.TileGroundMaterial >= 0)
            {
                _nativeRenderer?.Assets.RetireGround(new(value.TileGroundMaterial, Splat: false), _retired);
                _tileGroundMaterials[value.TileGroundMaterial] = null;
                _freeUploadedGroundMaterials.Push(value.TileGroundMaterial);
            }
            _meshes[mesh.Index] = null;
        }
        if (foliage is not null)
        {
            _nativeRenderer?.Assets.RetireFoliage(foliage, _retired);
            foliage.IsDisposed = true; foliage.Buffer = null; foliage.Pending = null;
            _foliageBatches.Remove(foliage);
            _foliageDraws.RemoveAll(draw => ReferenceEquals(draw.Batch, foliage));
            _foliageShadowDraws.RemoveAll(draw => ReferenceEquals(draw.Batch, foliage));
            ForgetPreparedFoliagePointSources(foliage);
            foliage.PreparedPointStream = null;
        }
    }
    // A non-null surface array makes this a relief material: the relief programs' set beside the plain one, and the
    // layers' program needs that pick each mesh's program. Each resource made here joins owner the moment it exists,
    // so whoever holds that list frees it if a later step throws, the second set included: an upload's own resource
    // list, or the public load's list of what it has not yet published.
    TileGroundMaterialHandle LoadTileGroundMaterial(IGpuTexture albedo, IGpuBuffer ubo,
        TerrainSamplerConfig? sampler, List<IDisposable> owner, bool reusableSlot, IGpuTexture? surface = null,
        TileGroundProgram[]? layerPrograms = null, GroundSource? native = null)
    {
        IGpuSampler? selected = sampler.HasValue ? LoadModel.CreateTerrainSampler(sampler.Value) : null;
        if (selected is not null) owner.Add(selected);
        var set = selected is null ? LoadModel.CreateTileGroundMaterialSet(ubo, albedo)
            : LoadModel.CreateTileGroundMaterialSet(ubo, albedo, selected);
        owner.Add(set);
        IGpuResourceSet? reliefSet = surface is null ? null
            : LoadModel.CreateTileGroundReliefMaterialSet(ubo, albedo, surface, selected);
        if (reliefSet is not null) owner.Add(reliefSet);
        var entry = new TileGroundMaterialEntry(albedo, ubo, set, selected, surface, reliefSet, layerPrograms);
        // Only upload-owned slots are reusable. Legacy handles keep their historical indices, including
        // unloaded slots, so a stale public handle can never resolve a native resource's material.
        if (reusableSlot && _freeUploadedGroundMaterials.TryPop(out int index))
        {
            _tileGroundMaterials[index] = entry;
            return new(index);
        }
        int slot = _tileGroundMaterials.Count;
        _tileGroundMaterials.EnsureCapacity(slot + 1);
        // Last, so that a refusal leaves only what this load retires itself.
        if (native is { } source) _nativeRenderer?.Assets.LoadGround(new(slot, Splat: false), in source, _retired);
        _tileGroundMaterials.Add(entry);
        return new(slot);
    }
}
