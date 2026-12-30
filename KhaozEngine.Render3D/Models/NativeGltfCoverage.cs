using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D;

internal sealed unsafe class NativeGltfCoverage(khaoz_gltf_counts counts)
{
    readonly khaoz_gltf_coverage_use[] uses = new khaoz_gltf_coverage_use[counts.coverage_uses];
    readonly uint[] sourceCorners = new uint[counts.rigid_corner_indices];
    readonly CoverageSkinInfluence[] influences = new CoverageSkinInfluence[counts.skin_influences];
    readonly khaoz_gltf_coverage_occurrence[] occurrences = new khaoz_gltf_coverage_occurrence[counts.coverage_occurrences];
    readonly khaoz_gltf_coverage_material[] materials = new khaoz_gltf_coverage_material[counts.coverage_materials];

    internal void Read(NativeGltfDocument document, khaoz_gltf_buffers buffers, NativeGltfRig rig)
    {
        if (counts.coverage == 0)
        {
            rig.Read(document, buffers);
            return;
        }

        khaoz_gltf_coverage coverage;
        fixed (khaoz_gltf_coverage_use* use = uses)
        fixed (uint* corner = sourceCorners)
        fixed (CoverageSkinInfluence* influence = influences)
        fixed (khaoz_gltf_coverage_occurrence* occurrence = occurrences)
        fixed (khaoz_gltf_coverage_material* material = materials)
        {
            buffers.coverage = &coverage;
            buffers.coverage_uses = use;
            buffers.rigid_corner_indices = corner;
            buffers.skin_influences = (khaoz_gltf_coverage_influence*)influence;
            buffers.coverage_occurrences = occurrence;
            buffers.coverage_materials = material;
            rig.Read(document, buffers);
        }
    }

    internal CoverageSourceTopology Topology(NativeGltfGeometry geometry, string identity, string hash, bool skin)
    {
        int vertexCount = skin ? influences.Length : sourceCorners.Length;
        int triangleCount = 0;
        foreach (var use in uses) triangleCount += (int)use.triangle_count;
        var positions = new Vector3[vertexCount];
        var vertices = new CoverageSourceVertex[vertexCount];
        var triangles = new CoverageSourceTriangle[triangleCount];
        var skinned = skin ? new SkinnedVertex[vertexCount] : [];
        int nextVertex = 0;
        int nextTriangle = 0;
        foreach (var use in uses)
        {
            int part = (int)use.part;
            int firstVertex = nextVertex;
            ReadOnlySpan<uint> indices = geometry.Indices(part).Span;
            int first = (int)use.first_element;
            for (int i = 0; i < use.element_count; i++, nextVertex++)
            {
                int sliceVertex = skin ? first + i : (int)indices[first + i];
                int original = skin ? i : (int)sourceCorners[nextVertex];
                if (skin) skinned[nextVertex] = geometry.SkinnedVertices(part)[sliceVertex];
                positions[nextVertex] = skin ? skinned[nextVertex].Position : geometry.RigidVertices(part)[sliceVertex].Position;
                vertices[nextVertex] = new((int)use.mesh, (int)use.primitive, original, use.node, part, sliceVertex);
            }
            for (int i = 0; i < use.triangle_count; i++)
            {
                int a = firstVertex + i * 3;
                int b = a + 1;
                int c = a + 2;
                if (skin)
                {
                    int corner = ((int)use.first_triangle + i) * 3;
                    a = firstVertex + (int)indices[corner] - first;
                    b = firstVertex + (int)indices[corner + 1] - first;
                    c = firstVertex + (int)indices[corner + 2] - first;
                }
                triangles[nextTriangle++] = new((int)use.mesh, (int)use.primitive, i, use.node, part, a, b, c);
            }
        }
        var placed = new CoverageSourceOccurrence[occurrences.Length];
        for (int i = 0; i < placed.Length; i++)
        {
            var row = occurrences[i];
            placed[i] = new((int)row.mesh, row.node, MemoryMarshal.Cast<float, Matrix4x4>(row.world.values)[0]);
        }
        var slices = new CoverageMaterialSlice[materials.Length];
        for (int i = 0; i < slices.Length; i++)
            slices[i] = new(i, unchecked((int)materials[i].material), materials[i].opaque != 0 ? 0 : 1);
        return new(identity, hash, positions, vertices, triangles, skinned, influences, placed, slices);
    }
}
