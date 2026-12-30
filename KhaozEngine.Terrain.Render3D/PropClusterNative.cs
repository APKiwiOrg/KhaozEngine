using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

/// <summary>Merges and thins the props of one cluster in one native call.</summary>
internal static unsafe class PropClusterNative
{
    // Room for a thinned forest cluster of 16,000 triangles. A short buffer reports what it needs, and a merge that
    // keeps every vertex has the counts of its sources.
    const int FirstVertices = 1 << 14;
    const int FirstIndices = 1 << 16;

    internal static PropClusterMesh Build(IReadOnlyList<PropPlacement> placements,
        IReadOnlyDictionary<string, GltfMesh> sourceMeshes, float weldCell, out long malformedCornersDropped)
    {
        ArgumentNullException.ThrowIfNull(placements);
        ArgumentNullException.ThrowIfNull(sourceMeshes);
        var props = ArrayPool<khaoz_producers_prop_placement>.Shared.Rent(placements.Count);
        var sources = new Sources(sourceMeshes);
        try
        {
            long vertices = 0, indices = 0;
            for (int i = 0; i < placements.Count; i++)
            {
                PropPlacement placement = placements[i];
                props[i] = new khaoz_producers_prop_placement
                {
                    scale = placement.Scale,
                    yaw = placement.Yaw,
                    mesh = sources.IndexOf(placement.Id, ref vertices, ref indices),
                };
                props[i].position[0] = placement.X;
                props[i].position[1] = placement.Y;
                props[i].position[2] = placement.Z;
            }
            bool thins = weldCell > 0f;
            fixed (khaoz_producers_prop_placement* propPointer = props)
            fixed (khaoz_producers_prop_mesh* meshPointer = CollectionsMarshal.AsSpan(sources.Table))
            {
                var desc = new khaoz_producers_prop_cluster_desc
                {
                    byte_size = (uint)sizeof(khaoz_producers_prop_cluster_desc),
                    abi_version = KHAOZ_NATIVE_ABI_VERSION,
                    placements = propPointer,
                    meshes = meshPointer,
                    placement_count = (uint)placements.Count,
                    mesh_count = (uint)sources.Table.Count,
                    placement_stride = (uint)sizeof(khaoz_producers_prop_placement),
                    mesh_stride = (uint)sizeof(khaoz_producers_prop_mesh),
                    vertex_stride = (uint)sizeof(ModelVertex),
                    cell = thins ? weldCell : 0f,
                };
                return Build(&desc, thins ? Math.Min(vertices, FirstVertices) : vertices,
                    Math.Min(indices, thins ? FirstIndices : indices), thins, out malformedCornersDropped);
            }
        }
        finally
        {
            sources.Release();
            ArrayPool<khaoz_producers_prop_placement>.Shared.Return(props);
        }
    }

    static PropClusterMesh Build(khaoz_producers_prop_cluster_desc* desc, long vertexRoom, long indexRoom, bool thins,
        out long malformedCornersDropped)
    {
        while (true)
        {
            var scratch = new Scratch(checked((int)vertexRoom), checked((int)indexRoom), pooledVertices: thins);
            try
            {
                khaoz_producers_prop_cluster_result result = default;
                int status;
                fixed (ModelVertex* vertexPointer = scratch.Vertices)
                fixed (Vector3* outlinePointer = scratch.Outlines)
                fixed (uint* indexPointer = scratch.Indices)
                {
                    var buffers = new khaoz_producers_prop_cluster_buffers
                    {
                        vertices = (khaoz_producers_model_vertex*)vertexPointer,
                        outline_normals = (float*)outlinePointer,
                        indices = indexPointer,
                        vertex_capacity = (uint)vertexRoom,
                        index_capacity = (uint)indexRoom,
                        vertex_stride = (uint)sizeof(ModelVertex),
                    };
                    status = khaoz_producers_prop_cluster(desc, &buffers, &result);
                }
                if (status == (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY
                    && (result.vertex_count > vertexRoom || result.index_count > indexRoom))
                {
                    vertexRoom = Math.Max(vertexRoom, result.vertex_count);
                    indexRoom = Math.Max(indexRoom, result.index_count);
                    continue;
                }
                Check(status);
                malformedCornersDropped = checked((long)result.dropped_corners);
                return new PropClusterMesh(scratch.Take(result));
            }
            finally
            {
                scratch.Return();
            }
        }
    }

    static void Check(int status)
    {
        if (status == (int)khaoz_status_code.KHAOZ_OK) return;
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY)
            throw new OutOfMemoryException(NativeGpuApi.Message("Merge props"));
        throw new InvalidOperationException(NativeGpuApi.Message($"The native prop merge refused with status {status}"));
    }

    /// <summary>The source meshes of one call, each pinned once.</summary>
    sealed class Sources(IReadOnlyDictionary<string, GltfMesh> meshes)
    {
        readonly Dictionary<string, uint> _index = new(StringComparer.Ordinal);
        readonly List<GCHandle> _pins = new();

        internal List<khaoz_producers_prop_mesh> Table { get; } = new();

        internal uint IndexOf(string id, ref long vertices, ref long indices)
        {
            if (!_index.TryGetValue(id, out uint index))
            {
                index = (uint)Table.Count;
                Table.Add(Pin(meshes.TryGetValue(id, out GltfMesh? mesh) ? mesh : null));
                _index.Add(id, index);
            }
            vertices += Table[(int)index].vertex_count;
            indices += Table[(int)index].index_count;
            return index;
        }

        // A mesh that is not there or has no vertex becomes the empty row, whose placements are left out.
        khaoz_producers_prop_mesh Pin(GltfMesh? mesh) => mesh is null || mesh.Vertices.Length == 0 ? default : new()
        {
            vertices = (khaoz_producers_model_vertex*)Pin(mesh.Vertices),
            indices = (uint*)Pin(mesh.Indices32),
            vertex_count = (uint)mesh.Vertices.Length,
            index_count = (uint)mesh.Indices32.Length,
        };

        nint Pin(Array array)
        {
            _pins.Add(GCHandle.Alloc(array, GCHandleType.Pinned));
            return _pins[^1].AddrOfPinnedObject();
        }

        internal void Release()
        {
            foreach (GCHandle pin in _pins) pin.Free();
        }
    }

    /// <summary>The output of one attempt. A merge that keeps every vertex writes its final vertices at once.</summary>
    readonly struct Scratch(int vertexRoom, int indexRoom, bool pooledVertices)
    {
        internal ModelVertex[] Vertices { get; } = pooledVertices
            ? ArrayPool<ModelVertex>.Shared.Rent(vertexRoom) : GC.AllocateUninitializedArray<ModelVertex>(vertexRoom);
        internal Vector3[] Outlines { get; } = pooledVertices
            ? ArrayPool<Vector3>.Shared.Rent(vertexRoom) : GC.AllocateUninitializedArray<Vector3>(vertexRoom);
        internal uint[] Indices { get; } = ArrayPool<uint>.Shared.Rent(indexRoom);

        internal PreparedMeshUpload Take(in khaoz_producers_prop_cluster_result result)
        {
            int vertices = (int)result.vertex_count, indices = (int)result.index_count;
            bool wide = result.index_bytes == sizeof(uint);
            var bounds = new MeshBounds(
                new Vector3(result.bounds_min[0], result.bounds_min[1], result.bounds_min[2]),
                new Vector3(result.bounds_max[0], result.bounds_max[1], result.bounds_max[2]));
            return PreparedMeshUpload.Finished(
                pooledVertices ? Vertices.AsSpan(0, vertices).ToArray() : Vertices,
                pooledVertices ? Outlines.AsSpan(0, vertices).ToArray() : Outlines,
                wide ? null : MemoryMarshal.Cast<uint, ushort>(Indices.AsSpan())[..indices].ToArray(),
                wide ? Indices.AsSpan(0, indices).ToArray() : null,
                bounds, (result.flags & KHAOZ_PRODUCERS_PROP_CLUSTER_FINITE) != 0,
                // The merge drops every tangent.
                untangented: true);
        }

        internal void Return()
        {
            if (pooledVertices)
            {
                ArrayPool<ModelVertex>.Shared.Return(Vertices);
                ArrayPool<Vector3>.Shared.Return(Outlines);
            }
            ArrayPool<uint>.Shared.Return(Indices);
        }
    }
}
