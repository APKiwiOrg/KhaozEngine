using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Builds shared geometric extrusion normals for rigid outline hulls.</summary>
internal static unsafe class OutlineNormalBuilder
{
    internal static Vector3[] Build(ModelVertex[] vertices, uint[] indices)
    {
        var normals = new Vector3[vertices.Length];
        fixed (ModelVertex* source = vertices)
        fixed (uint* triangles = indices)
        fixed (Vector3* destination = normals)
        {
            var part = Part(source, vertices.Length, triangles, indices.Length, destination);
            Build(&part, 1);
        }
        return normals;
    }

    internal static Vector3[][] Build(IReadOnlyList<GltfMeshPart> parts)
    {
        int count = parts.Count;
        var normals = new Vector3[count][];
        var pins = new GCHandle[checked(count * 3)];
        var descriptors = new khaoz_assets_outline_part[count];
        try
        {
            for (int i = 0; i < count; i++)
            {
                GltfMesh mesh = parts[i].Mesh;
                normals[i] = new Vector3[mesh.Vertices.Length];
                pins[i * 3] = GCHandle.Alloc(mesh.Vertices, GCHandleType.Pinned);
                pins[i * 3 + 1] = GCHandle.Alloc(mesh.Indices32, GCHandleType.Pinned);
                pins[i * 3 + 2] = GCHandle.Alloc(normals[i], GCHandleType.Pinned);
                descriptors[i] = Part((ModelVertex*)pins[i * 3].AddrOfPinnedObject(), mesh.Vertices.Length,
                    (uint*)pins[i * 3 + 1].AddrOfPinnedObject(), mesh.Indices32.Length,
                    (Vector3*)pins[i * 3 + 2].AddrOfPinnedObject());
            }
            fixed (khaoz_assets_outline_part* table = descriptors)
                Build(table, count);
        }
        finally
        {
            foreach (GCHandle pin in pins)
                if (pin.IsAllocated)
                    pin.Free();
        }
        return normals;
    }

    static khaoz_assets_outline_part Part(ModelVertex* vertices, int vertexCount, uint* indices, int indexCount,
        Vector3* normals) => new()
    {
        vertices = vertices,
        vertex_bytes = (ulong)vertexCount * ModelVertex.SizeInBytes,
        vertex_count = (uint)vertexCount,
        vertex_stride = ModelVertex.SizeInBytes,
        indices = indices,
        index_bytes = (ulong)indexCount * sizeof(uint),
        index_count = (uint)indexCount,
        normals = (float*)normals,
        normal_bytes = (ulong)vertexCount * (uint)sizeof(Vector3)
    };

    static void Build(khaoz_assets_outline_part* parts, int count)
    {
        var desc = new khaoz_assets_outline_desc
        {
            size = (uint)sizeof(khaoz_assets_outline_desc),
            version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            parts = parts,
            part_count = (uint)count
        };
        int status = KhaozNative.khaoz_assets_outline_normals(&desc);
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY)
            throw new OutOfMemoryException(NativeGpuApi.Message("Build outline normals"));
        if (status != (int)khaoz_status_code.KHAOZ_OK)
            throw new InvalidOperationException(NativeGpuApi.Message("Build outline normals"));
    }
}
