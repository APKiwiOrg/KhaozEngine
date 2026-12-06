using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Tests.Physics;

internal static class CapsuleContactMeshCoverageFixture
{
    private static readonly Vector3[] Floor = [new(-1f, 0f, -1f), new(1f, 0f, 1f), new(-1f, 0f, 1f)];

    internal static TriangleMeshShape OverBepuSmoothingLimit()
    {
        var indices = new int[1025 * Floor.Length];
        for (int i = 0; i < indices.Length; i++) indices[i] = i % Floor.Length;
        return new(Floor, indices);
    }

    internal static TriangleMeshShape AtJoltWorkLimit(bool overLimit)
    {
        int count = PhysicsCandidateIndex.MaximumWork + (overLimit ? 1 : 0);
        var vertices = new Vector3[count * Floor.Length];
        vertices[0] = new(-1, 0, -1);
        vertices[1] = new(1, 0, -1);
        vertices[2] = new(0, 0, 1);
        for (int i = 1; i < count; i++)
        {
            // The far faces keep the mesh in the shell's broad phase without adding local contacts.
            Vector3 corner = new(2 + i % 64 / 16f, 1, i / 64 / 16f);
            int start = i * 3;
            vertices[start] = corner;
            vertices[start + 1] = corner + new Vector3(1 / 32f, 0, 0);
            vertices[start + 2] = corner + new Vector3(0, 0, 1 / 32f);
        }
        return new(vertices, Enumerable.Range(0, vertices.Length).ToArray());
    }
}
