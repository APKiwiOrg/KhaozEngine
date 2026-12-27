using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

/// <summary>Skinned mesh upload transaction and retained per-mesh material state.</summary>
public sealed partial class Scene3D
{
    /// <summary>Upload a skinned mesh to the GPU once. Returns a handle to draw it with
    /// <see cref="DrawSkinned(KhaozEngine.Render3D.SkinnedMeshHandle, System.ReadOnlySpan{System.Numerics.Matrix4x4}, System.Numerics.Matrix4x4, KhaozEngine.Primitives.Color)"/>.
    /// Untextured meshes sample the 1x1 white default, so their colour is the baked vertex colour times any
    /// per-instance tint.</summary>
    public SkinnedMeshHandle LoadSkinnedMesh(SkinnedGltfMesh mesh) =>
        LoadSkinnedInternal(mesh, null, null, null, null, null, default);

    /// <summary>Upload a skinned mesh and bind <paramref name="texture"/> as its albedo
    /// (<c>texRgb * vColor * vTint</c>). An invalid handle falls back to untextured.</summary>
    public SkinnedMeshHandle LoadSkinnedMesh(SkinnedGltfMesh mesh, TextureHandle texture)
    {
        IGpuTexture? albedo = TextureOrNull(texture);
        return LoadSkinnedInternal(mesh, albedo, null, null, null, null, new SurfaceMaps(texture));
    }

    /// <summary>Upload a skinned mesh and bind a full PBR-lite material (<paramref name="maps"/>): albedo +
    /// optional normal + optional roughness + optional emissive, mirroring <see cref="LoadMesh(GltfMesh,SurfaceMaps)"/>.
    /// Invalid handles fall back to the renderer defaults (white albedo / flat normal / zero roughness / white
    /// emissive). Normal perturbation requires the mesh to carry tangents. Skinned glTF via <see cref="GltfLoader.LoadSkinned(string)"/> or
    /// <see cref="SkinnedMeshBuilder"/> output both compute them. A tangent-less skinned vertex is lit by its
    /// geometric normal. The tangent rides the skin deform on either skinning path, so the TBN tracks the pose.
    /// The mesh borrows the textures: the caller keeps owning them.</summary>
    public SkinnedMeshHandle LoadSkinnedMesh(SkinnedGltfMesh mesh, SurfaceMaps maps) =>
        LoadSkinnedMesh(mesh, maps, ownedTextures: null);

    // ownedTextures are references this mesh takes over from the residency, released when it unloads.
    SkinnedMeshHandle LoadSkinnedMesh(SkinnedGltfMesh mesh, SurfaceMaps maps, TextureHandle[]? ownedTextures)
    {
        IGpuBuffer? materialParams = CreateEmissiveParams(maps.EmissiveFactor);
        SkinnedMeshHandle handle;
        try
        {
            handle = LoadSkinnedInternal(mesh, TextureOrNull(maps.Albedo), TextureOrNull(maps.Normal),
                TextureOrNull(maps.Roughness), TextureOrNull(maps.Emissive), materialParams, in maps);
        }
        catch
        {
            materialParams?.Dispose();
            throw;
        }
        RecordSkinnedMaterial(handle, ownedTextures, materialParams);
        return handle;
    }

    SkinnedMeshHandle LoadSkinnedInternal(
        SkinnedGltfMesh mesh,
        IGpuTexture? albedo,
        IGpuTexture? normal,
        IGpuTexture? roughness,
        IGpuTexture? emissive,
        IGpuBuffer? materialParams,
        in SurfaceMaps maps)
    {
        if (mesh.Coverage is not null) mesh = RetainSkinningSource(mesh);
        IGpuBuffer? vertexBuffer = null;
        IGpuBuffer? indexBuffer = null;
        IGpuResourceSet? material = null;
        IGpuResourceSet? skinnedMaterial = null;
        IGpuResourceSet? outlineMaterial = null;
        try
        {
            if (_nativeRenderer is null)
            {
                vertexBuffer = _gd.Factory.CreateBuffer(new GpuBufferDescription(
                    (uint)(mesh.Vertices.Length * SkinnedVertex.SizeInBytes), GpuBufferUsage.VertexBuffer));
                _gd.UpdateBuffer(vertexBuffer, 0, mesh.Vertices);
                indexBuffer = CreateIndexBuffer(mesh.Indices32, mesh.IndexFormat);

                // Both sets share one params buffer: the CPU-skinned path binds the model-layout set and the GPU path
                // the skinned fragment set, and either way the material glows the same.
                bool hasMaterial = albedo is not null || normal is not null || roughness is not null || emissive is not null
                    || materialParams is not null;
                material = hasMaterial ? _model.CreateMaterialSet(albedo, normal, roughness, emissive, materialParams) : null;
                skinnedMaterial = hasMaterial
                    ? _model.CreateSkinnedMaterialSet(albedo, normal, roughness, emissive, materialParams)
                    : null;
                outlineMaterial = albedo is null ? null : _targetOutlines.CreateMaterialSet(albedo);
            }

            bool extended = _nativeRenderer is null
                ? _model.UsesExtendedMaterial(material)
                : NativeSceneAssets.UsesExtendedMaterial(in maps);
            MeshBounds bounds = MeshBounds.FromVertices(mesh.Vertices);
            var entry = new SkinnedMeshEntry(
                vertexBuffer, indexBuffer, mesh.Indices32.Length, mesh.IndexFormat,
                material, skinnedMaterial, outlineMaterial, maps.AlphaCutoff, mesh, in bounds, extendedMaterial: extended);
            return PublishNativeSkin(_skinnedSlots.SlotCount, StoreSkinnedEntry(entry, mesh.Vertices), in maps);
        }
        catch
        {
            vertexBuffer?.Dispose();
            indexBuffer?.Dispose();
            material?.Dispose();
            skinnedMaterial?.Dispose();
            outlineMaterial?.Dispose();
            throw;
        }
    }

    // Takes a slot for a complete entry and its CPU skinning vertices. Nothing can fail once the slot is taken.
    SkinnedMeshHandle StoreSkinnedEntry(SkinnedMeshEntry entry, SkinnedVertex[] cpuVertices)
    {
        int index = _skinnedSlots.Alloc(out int generation);
        if (index < _skinnedMeshes.Count)
        {
            _skinnedMeshes[index] = entry;
            _skinnedCpuVerts[index] = cpuVertices;
        }
        else
        {
            _skinnedMeshes.Add(entry);
            _skinnedCpuVerts.Add(cpuVertices);
        }
        return new SkinnedMeshHandle(index, generation, _coverageSceneStamp);
    }

    static SkinnedGltfMesh RetainSkinningSource(SkinnedGltfMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Coverage is { } coverage && !coverage.Matches(mesh))
            throw coverage.Source.Error(HostCoverageRefusal.MeshChanged, "Annotated mesh changed before upload.");
        Skeleton? skeleton = mesh.Skeleton;
        if (skeleton is not null)
            skeleton = new Skeleton((int[])skeleton.ParentIndices.Clone(), (JointPose[])skeleton.RestLocal.Clone(),
                (int[])skeleton.NodeLogicalIndex.Clone(), (int[])skeleton.JointToNode.Clone(), skeleton.NodeNames);
        return new SkinnedGltfMesh((SkinnedVertex[])mesh.Vertices.Clone(), (uint[])mesh.Indices32.Clone(),
            (Matrix4x4[])mesh.InverseBind.Clone(), (Matrix4x4[])mesh.RestPose.Clone(), skeleton)
        { Coverage = mesh.Coverage, CoverageSkeletonOwner = mesh.CoverageSkeletonOwner ?? mesh.Skeleton };
    }

    /// <summary>The index list a live skinned mesh draws, borrowed and never written. The attachment outfit layer
    /// reads it to build views over a cached attachment mesh without keeping a second copy.</summary>
    internal ReadOnlyMemory<uint> SkinnedSourceIndices(SkinnedMeshHandle handle) =>
        _skinnedSlots.IsValid(handle.Index, handle.Generation) && _skinnedMeshes[handle.Index] is { } entry
            ? entry.Source.Indices32
            : throw new ArgumentException("A skinned mesh's indices need a live handle.", nameof(handle));

    /// <summary>Detached copy of the upload source. Never returns the live entry's arrays.</summary>
    internal SkinnedGltfMesh SkinnedSourceSnapshotForTests(SkinnedMeshHandle handle) =>
        RetainSkinningSource(_skinnedMeshes[handle.Index]!.Source);

    /// <summary>Number of skinned mesh slots still holding a live GPU mesh. For lifetime diagnostics.</summary>
    internal int LiveSkinnedMeshCount
    {
        get { int count = 0; foreach (SkinnedMeshEntry? mesh in _skinnedMeshes) if (mesh is not null) count++; return count; }
    }

    internal float SkinnedAlphaCutoffAt(SkinnedMeshHandle handle) =>
        _skinnedMeshes[handle.Index]!.AlphaCutoff;
    internal IGpuResourceSet? SkinnedCpuMaterialSetAt(SkinnedMeshHandle handle) =>
        ManagedOnly()._skinnedMeshes[handle.Index]?.MaterialSet;
    internal IGpuResourceSet? SkinnedGpuMaterialSetAt(SkinnedMeshHandle handle) =>
        ManagedOnly()._skinnedMeshes[handle.Index]?.SkinnedMaterialSet;
    internal IGpuResourceSet? SkinnedOutlineMaterialSetAt(SkinnedMeshHandle handle) =>
        ManagedOnly()._skinnedMeshes[handle.Index]?.OutlineMaterialSet;

    sealed class SkinnedMeshEntry
    {
        public readonly IGpuBuffer Vb, Ib;
        public readonly int IndexCount;
        public readonly GpuIndexFormat IndexFormat;
        public readonly IGpuResourceSet? MaterialSet;
        public readonly IGpuResourceSet? SkinnedMaterialSet;
        public readonly IGpuResourceSet? OutlineMaterialSet;
        public readonly float AlphaCutoff;
        public readonly Matrix4x4[] InverseBind;
        public readonly SkinnedGltfMesh Source;
        public MeshBounds Bounds;
        // The source slot a view draws over, or -1 for a loaded mesh.
        public readonly int ViewOf;
        // Displaced views own Vb even when their displacement is zero.
        public readonly double? ViewDisplacement;
        public readonly bool ExtendedMaterial;

        public bool IsView => ViewOf >= 0;
        public IGpuBuffer? OwnedViewVertexBuffer => ViewDisplacement.HasValue ? Vb : null;

        public SkinnedMeshEntry(
            IGpuBuffer? vb,
            IGpuBuffer? ib,
            int indexCount,
            GpuIndexFormat indexFormat,
            IGpuResourceSet? materialSet,
            IGpuResourceSet? skinnedMaterialSet,
            IGpuResourceSet? outlineMaterialSet,
            float alphaCutoff,
            SkinnedGltfMesh source,
            in MeshBounds bounds,
            int viewOf = -1,
            double? viewDisplacement = null,
            bool extendedMaterial = false)
        {
            Vb = vb!;
            Ib = ib!;
            IndexCount = indexCount;
            IndexFormat = indexFormat;
            MaterialSet = materialSet;
            SkinnedMaterialSet = skinnedMaterialSet;
            OutlineMaterialSet = outlineMaterialSet;
            AlphaCutoff = alphaCutoff;
            Source = source;
            InverseBind = source.InverseBind;
            Bounds = bounds;
            ViewOf = viewOf;
            ViewDisplacement = viewDisplacement;
            ExtendedMaterial = extendedMaterial;
        }

        /// <summary>This view over the source's current material sets, after a replacement rebuilt them.</summary>
        public SkinnedMeshEntry WithSourceSets(SkinnedMeshEntry source) => new(Vb, Ib, IndexCount, IndexFormat,
            source.MaterialSet, source.SkinnedMaterialSet, source.OutlineMaterialSet, AlphaCutoff, Source, in Bounds,
            ViewOf, ViewDisplacement, source.ExtendedMaterial);
    }
}
