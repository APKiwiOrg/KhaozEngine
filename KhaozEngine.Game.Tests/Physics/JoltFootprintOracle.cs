using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Physics;

internal sealed record CapturedPolyhedronFace(OracleFace Face, V[] Real, float InstallationErrorMetres);

internal static class JoltFootprintOracle
{
    internal static void AssertAtomicMeshCookingRefusal(JoltPhysicsWorld world, Func<StaticHandle> install)
    {
        var geometry = (IPhysicsStaticGeometrySource)world;
        long generation = geometry.StaticGeometryGeneration;
        Assert.Empty(world.CopyLiveLeafBounds());
        var refusal = Assert.Throws<PhysicsWorldException>(() => install());
        Assert.Equal(PhysicsWorldFailureReason.MeshCookingTriangleLoss, refusal.Reason);
        Assert.Equal(generation, geometry.StaticGeometryGeneration);
        Assert.Empty(world.CopyLiveLeafBounds());
    }

    internal static List<CapturedPolyhedronFace> CapturePolyhedra(JoltPhysicsWorld world, StaticHandle owner,
        IReadOnlySet<int>? excludedLeaves)
    {
        using var lease = world.AcquireQueryReadLease();
        return CaptureUnderRead(world, owner, excludedLeaves);
    }

    internal static List<CapturedPolyhedronFace> CaptureUnderRead(JoltPhysicsWorld world, StaticHandle owner,
        IReadOnlySet<int>? excludedLeaves = null)
    {
        ulong shape = world.InstalledStatics[owner.Value].shape;
        var leaves = world.CopyShapeLeaves(shape);
        var faces = world.CopyShapeFaces(shape);
        var vertices = world.CopyShapeVertices(shape);
        var result = new List<CapturedPolyhedronFace>();
        foreach (var placed in world.CopyLiveLeafBounds().Where(row => row.logical_id == (ulong)owner.Value))
        {
            if (excludedLeaves?.Contains(checked((int)placed.leaf_id)) == true) continue;
            var leaf = leaves[placed.leaf_id];
            var pose = new Pose(Vector(placed.pose.position), new(placed.pose.orientation.x,
                placed.pose.orientation.y, placed.pose.orientation.z, placed.pose.orientation.w));
            int offset = checked((int)leaf.leaf_id * 256);
            if (leaf.kind == (uint)khaoz_shape_kind.KHAOZ_SHAPE_BOX)
            {
                foreach (var face in SupportNeighborhoodOracle.Box(owner, Vector(leaf.parameters), Pose.Identity))
                {
                    var local = face.Vertices.Select(point => new Vector3((float)point.X, (float)point.Y, (float)point.Z));
                    result.Add(Transform(owner, offset + face.ElementId, pose, local, leaf.max_vertex_error, face.CornerSlots));
                }
                continue;
            }
            if (leaf.kind == (uint)khaoz_shape_kind.KHAOZ_SHAPE_MESH)
            {
                foreach (var triangle in world.CopyShapeTriangles(shape))
                    result.Add(Transform(owner, checked((int)triangle.feature_id), pose,
                        [Vector(triangle.a), Vector(triangle.c), Vector(triangle.b)], leaf.max_vertex_error));
                continue;
            }
            Assert.Equal((uint)khaoz_shape_kind.KHAOZ_SHAPE_HULL, leaf.kind);
            var loops = faces.Where(face => face.leaf_id == leaf.leaf_id).ToArray();
            var interior = OracleVector.From(Vector3.Zero);
            int corners = 0;
            foreach (var face in loops)
                for (int i = 0; i < face.vertex_count; i++, corners++)
                    interior += OracleVector.From(Vector(vertices[checked((int)face.first_vertex) + i].position));
            interior *= 1.0 / corners;
            foreach (var face in loops)
            {
                int first = checked((int)face.first_vertex), count = checked((int)face.vertex_count);
                var local = new Vector3[count];
                var ids = new int[count];
                for (int i = 0; i < count; i++)
                {
                    local[i] = Vector(vertices[first + i].position);
                    ids[i] = checked((int)vertices[first + i].feature_id);
                }
                if (OracleVector.Dot(Area(local), OracleVector.From(local[0]) - interior) < 0)
                {
                    System.Array.Reverse(local);
                    System.Array.Reverse(ids);
                }
                result.Add(Transform(owner, offset + checked((int)face.feature_id), pose, local, leaf.max_vertex_error, ids));
            }
        }
        Assert.NotEmpty(result);
        return result;
    }

    // Outward winding comes from the convex solid itself: a loop's area vector points away from an interior point.
    private static OracleVector Area(Vector3[] loop)
    {
        var area = OracleVector.From(Vector3.Zero);
        for (int i = 0; i < loop.Length; i++)
            area += OracleVector.Cross(OracleVector.From(loop[i]), OracleVector.From(loop[(i + 1) % loop.Length]));
        return area;
    }

    private static CapturedPolyhedronFace Transform(StaticHandle owner, int feature, Pose pose,
        IEnumerable<Vector3> local, float installationErrorMetres, int[]? ids = null)
    {
        var points = local.Select(V.From).ToArray();
        V position = V.From(pose.Position);
        M real = Real(pose.Orientation), represented = JoltRepresented(pose.Orientation);
        V[] exact = points.Select(point => represented.Apply(point) + position).ToArray();
        var vertices = exact.Select(point => new OracleVector(Double(point.X), Double(point.Y), Double(point.Z))).ToArray();
        return new(new(owner, feature, vertices) { ExactVertices = exact, CornerSlots = ids },
            points.Select(point => real.Apply(point) + position).ToArray(), installationErrorMetres);
    }

    private static double Double(R value) => (double)value.Numerator / (double)value.Denominator;
    private static Vector3 Vector(khaoz_vec3 value) => new(value.x, value.y, value.z);
}
