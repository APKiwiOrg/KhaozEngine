using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltStaticEvidenceCapacityTests
{
    [NativeTheory]
    [InlineData(18, PhysicsEvidenceStatus.Complete)]
    [InlineData(17, PhysicsEvidenceStatus.CapacityExceeded)]
    public void OneCellCaptureIncludesTheFullRegionMeshBoundary(int limit, PhysicsEvidenceStatus expectedStatus)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var translation = new Vector3(8, 2, -96);
        const int side = 64, cell = 48;
        StaticHandle owner = world.AddStatic(RegionMesh(side), Pose.At(translation));
        using var lease = world.AcquireQueryReadLease();
        var visited = new HashSet<int>();
        var lower = new Vector3(cell, -1, cell) + translation;
        var upper = new Vector3(cell + 1, 1, cell + 1) + translation;

        Assert.Equal(expectedStatus, world.CaptureStaticEvidence(lease, lower, upper, limit, Visit));
        if (expectedStatus == PhysicsEvidenceStatus.CapacityExceeded)
        {
            Assert.Empty(visited);
            return;
        }

        var expected = new HashSet<int>();
        for (int z = cell - 1; z <= cell + 1; z++)
            for (int x = cell - 1; x <= cell + 1; x++)
            {
                int first = 2 * (z * side + x);
                expected.Add(first);
                expected.Add(first + 1);
            }
        Assert.Equal(expected.Order(), visited.Order());

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices)
        {
            Assert.Equal(owner, face.Static);
            Assert.Equal(PhysicsEvidenceKind.Triangle, face.Kind);
            Assert.Equal(3, vertices.Length);
            Assert.True(visited.Add(face.Feature));
            return true;
        }
    }

    private static TriangleMeshShape RegionMesh(int side)
    {
        int row = side + 1;
        var vertices = new Vector3[row * row];
        for (int z = 0; z < row; z++)
            for (int x = 0; x < row; x++)
                vertices[z * row + x] = new(x, 0, z);

        var indices = new int[side * side * 6];
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                int a = z * row + x;
                int start = (z * side + x) * 6;
                indices[start] = a;
                indices[start + 1] = a + row;
                indices[start + 2] = a + 1;
                indices[start + 3] = a + 1;
                indices[start + 4] = a + row;
                indices[start + 5] = a + row + 1;
            }
        return new(vertices, indices);
    }
}
