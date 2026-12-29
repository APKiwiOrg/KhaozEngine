using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D;

internal sealed unsafe class NativeGltfGeometry
{
    internal readonly khaoz_gltf_part[] Parts;
    readonly ModelVertex[][] rigid;
    readonly SkinnedVertex[][] skinned;
    readonly uint[][] indices;
    readonly NativeGltfRig rig;
    internal readonly NativeGltfCoverage Coverage;

    internal NativeGltfGeometry(NativeGltfDocument document, khaoz_gltf_kind kind,
        ReadOnlySpan<khaoz_gltf_vec4> colors = default, bool releaseDocument = false)
    {
        var counts = document.Build(kind, colors);
        Parts = new khaoz_gltf_part[counts.parts];
        rig = new(counts);
        Coverage = new(counts);
        bool split = counts.parts > 1;
        using var vertices = new PartBuffer<ModelVertex>(counts.vertices, split);
        using var skinnedVertices = new PartBuffer<SkinnedVertex>(counts.skinned_vertices, split);
        using var partIndices = new PartBuffer<uint>(counts.indices, split);

        fixed (ModelVertex* vertex = vertices.Single)
        fixed (SkinnedVertex* skinnedVertex = skinnedVertices.Single)
        fixed (uint* index = partIndices.Single)
        fixed (khaoz_gltf_part* part = Parts)
        {
            khaoz_gltf_buffers buffers = new()
            {
                capacity = counts,
                vertices = (khaoz_gltf_vertex*)(split ? vertices.Packed : vertex),
                skinned_vertices = (khaoz_gltf_skinned_vertex*)(split ? skinnedVertices.Packed : skinnedVertex),
                indices = split ? partIndices.Packed : index,
                parts = part,
            };
            Coverage.Read(document, buffers, rig);
        }

        if (releaseDocument) document.Dispose();

        bool hasRigid = counts.vertices != 0;
        bool hasSkin = counts.skinned_vertices != 0;
        rigid = hasRigid ? new ModelVertex[Parts.Length][] : [];
        skinned = hasSkin ? new SkinnedVertex[Parts.Length][] : [];
        indices = new uint[Parts.Length][];
        for (int i = 0; i < Parts.Length; i++)
        {
            if (hasRigid) rigid[i] = vertices.Part(Parts[i].vertices);
            if (hasSkin) skinned[i] = skinnedVertices.Part(Parts[i].vertices);
            indices[i] = partIndices.Part(Parts[i].indices);
        }
    }

    internal GltfMesh Rigid(int part) => new(rigid[part], indices[part]);

    internal SkinnedGltfMesh Skinned(int part) =>
        new(skinned[part], indices[part], rig.InverseBinds, rig.RestWorlds, rig.Skeleton);

    internal Skeleton Skeleton => rig.Skeleton!;

    internal ReadOnlyMemory<uint> Indices(int part) => indices[part];

    internal ReadOnlySpan<ModelVertex> RigidVertices(int part) => rigid[part];

    internal ReadOnlySpan<SkinnedVertex> SkinnedVertices(int part) => skinned[part];

    readonly struct PartBuffer<T> : IDisposable where T : unmanaged
    {
        internal readonly T[] Single;
        internal readonly T* Packed;

        internal PartBuffer(uint count, bool pack)
        {
            // The ABI writes contiguous tables. When they contain several parts, split directly into their owned arrays.
            Single = pack ? [] : GC.AllocateUninitializedArray<T>((int)count);
            Packed = pack && count != 0 ? (T*)NativeMemory.Alloc(count, (nuint)sizeof(T)) : null;
        }

        internal T[] Part(khaoz_gltf_range range) =>
            Packed is null ? Single : new ReadOnlySpan<T>(Packed + range.first, (int)range.count).ToArray();

        public void Dispose() => NativeMemory.Free(Packed);
    }
}
