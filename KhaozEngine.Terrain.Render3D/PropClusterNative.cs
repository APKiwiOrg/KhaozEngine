using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

/// <summary>Merges and thins the props of one cluster in one native call.</summary>
internal static unsafe class PropClusterNative
{
    internal static PropClusterMesh Build(IReadOnlyList<PropPlacement> placements,
        IReadOnlyDictionary<string, GltfMesh> sourceMeshes, float weldCell, out long malformedCornersDropped)
    {
        ArgumentNullException.ThrowIfNull(placements);
        ArgumentNullException.ThrowIfNull(sourceMeshes);
        var props = ArrayPool<khaoz_producers_prop_placement>.Shared.Rent(placements.Count);
        var sources = new Sources(sourceMeshes);
        try
        {
            for (int i = 0; i < placements.Count; i++)
            {
                PropPlacement placement = placements[i];
                props[i] = new khaoz_producers_prop_placement
                {
                    scale = placement.Scale,
                    yaw = placement.Yaw,
                    mesh = sources.IndexOf(placement.Id),
                };
                props[i].position[0] = placement.X;
                props[i].position[1] = placement.Y;
                props[i].position[2] = placement.Z;
            }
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
                    cell = weldCell > 0f ? weldCell : 0f,
                };
                khaoz_producers_prop_cluster_result result = default;
                Check(khaoz_producers_prop_cluster(&desc, &result));
                using var owner = new NativeProducerResult(result.token);
                malformedCornersDropped = checked((long)result.dropped_corners);
                return new PropClusterMesh(Upload(owner, result));
            }
        }
        finally
        {
            sources.Release();
            ArrayPool<khaoz_producers_prop_placement>.Shared.Return(props);
        }
    }

    static PreparedMeshUpload Upload(NativeProducerResult owner, in khaoz_producers_prop_cluster_result result)
    {
        bool wide = result.index_bytes == sizeof(uint);
        var bounds = new MeshBounds(
            new Vector3(result.bounds_min[0], result.bounds_min[1], result.bounds_min[2]),
            new Vector3(result.bounds_max[0], result.bounds_max[1], result.bounds_max[2]));
        return PreparedMeshUpload.Finished(
            owner.Rows((ModelVertex*)result.vertices, result.vertex_count).ToArray(),
            owner.Rows((Vector3*)result.outline_normals, result.vertex_count).ToArray(),
            wide ? null : owner.Rows((ushort*)result.indices, result.index_count).ToArray(),
            wide ? owner.Rows((uint*)result.indices, result.index_count).ToArray() : null,
            bounds, (result.flags & KHAOZ_PRODUCERS_PROP_CLUSTER_FINITE) != 0,
            // The merge drops every tangent.
            untangented: true);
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

        internal uint IndexOf(string id)
        {
            if (!_index.TryGetValue(id, out uint index))
            {
                index = (uint)Table.Count;
                Table.Add(Pin(meshes.TryGetValue(id, out GltfMesh? mesh) ? mesh : null));
                _index.Add(id, index);
            }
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
}
