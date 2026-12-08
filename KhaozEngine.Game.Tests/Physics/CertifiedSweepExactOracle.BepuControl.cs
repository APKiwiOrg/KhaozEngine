using System.Collections.Generic;
using System.Numerics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Physics;

internal static partial class CertifiedSweepExactOracle
{
    internal static (double Lower, double Upper) CurvedEntry(BepuPhysicsWorld world, StaticHandle handle,
        Vector3 centre, float radius, Vector3 delta)
    {
        using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
        var simulation = CertifiedGeneralSweepFixture.Sim(world);
        var entry = CertifiedGeneralSweepFixture.Static(world, handle);
        simulation.Statics.GetDescription(entry.Handle, out var installed);
        var pose = installed.Pose;
        TypedIndex index = entry.Shape;
        if (index.Type == default(Compound).TypeId)
        {
            ref Compound wrapper = ref simulation.Shapes.GetShape<Compound>(index.Index);
            Assert.Equal(1, wrapper.Children.Length);
            var child = wrapper.Children[0];
            Compound.GetWorldPose(child.LocalPose, pose, out var composed);
            pose = composed;
            index = child.ShapeIndex;
        }
        R leafRadius, half;
        bool cylinder = index.Type == default(Cylinder).TypeId;
        if (cylinder)
        {
            ref Cylinder shape = ref simulation.Shapes.GetShape<Cylinder>(index.Index);
            leafRadius = R.From(shape.Radius); half = R.From(shape.HalfLength);
        }
        else if (index.Type == default(Capsule).TypeId)
        {
            ref Capsule shape = ref simulation.Shapes.GetShape<Capsule>(index.Index);
            leafRadius = R.From(shape.Radius); half = R.From(shape.HalfLength);
        }
        else
        {
            Assert.Equal(default(Sphere).TypeId, index.Type);
            leafRadius = R.From(simulation.Shapes.GetShape<Sphere>(index.Index).Radius); half = R.Zero;
        }
        lease.AssertCurrent();
        return CurvedEntry(new(pose.Position, pose.Orientation), leafRadius, half, cylinder, centre, radius, delta);
    }

    internal static (double Lower, double Upper) BoxEntry(BepuPhysicsWorld world, StaticHandle handle,
        Vector3 centre, float radius, float halfCylinderLength, Vector3 delta)
    {
        using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
        var simulation = world.SimulationForTests;
        var handles = world.StaticHandlesForTests;
        var entry = handles[handle.Value];
        simulation.Statics.GetDescription(entry.Handle, out var installed);
        Assert.Equal(default(Box).TypeId, entry.Shape.Type);
        ref Box box = ref simulation.Shapes.GetShape<Box>(entry.Shape.Index);
        var result = BoxEntry(new Vector3(box.HalfWidth, box.HalfHeight, box.HalfLength),
            new(installed.Pose.Position, installed.Pose.Orientation), centre, radius, halfCylinderLength, delta);
        lease.AssertCurrent();
        return result;
    }

    internal static (double Lower, double Upper) HullEntry(BepuPhysicsWorld world, StaticHandle handle,
        Vector3 centre, float radius, float halfCylinderLength, Vector3 delta)
    {
        using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
        var simulation = CertifiedGeneralSweepFixture.Sim(world);
        var entry = CertifiedGeneralSweepFixture.Static(world, handle);
        simulation.Statics.GetDescription(entry.Handle, out var installed);
        var pose = installed.Pose;
        TypedIndex index = entry.Shape;
        if (index.Type == default(Compound).TypeId)
        {
            ref Compound compound = ref simulation.Shapes.GetShape<Compound>(index.Index);
            Assert.Equal(1, compound.Children.Length);
            var child = compound.Children[0];
            Compound.GetWorldPose(child.LocalPose, pose, out var worldPose);
            pose = worldPose;
            index = child.ShapeIndex;
        }
        Assert.Equal(default(ConvexHull).TypeId, index.Type);
        ref ConvexHull hull = ref simulation.Shapes.GetShape<ConvexHull>(index.Index);
        var points = new HashSet<V>();
        for (int face = 0; face < hull.FaceToVertexIndicesStart.Length; face++)
        {
            hull.GetVertexIndicesForFace(face, out var indices);
            for (int i = 0; i < indices.Length; i++)
            {
                hull.GetPoint(indices[i], out Vector3 point);
                points.Add(V.From(point));
            }
        }
        var result = PolyhedralEntry(points, new(pose.Position, pose.Orientation), centre, radius, halfCylinderLength, delta);
        lease.AssertCurrent();
        return result;
    }

    internal static (double Lower, double Upper) TriangleEntry(BepuPhysicsWorld world, StaticHandle handle,
        int triangleIndex, Vector3 centre, float radius, float halfCylinderLength, Vector3 delta)
    {
        using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
        var simulation = CertifiedGeneralSweepFixture.Sim(world);
        var entry = CertifiedGeneralSweepFixture.Static(world, handle);
        simulation.Statics.GetDescription(entry.Handle, out var installed);
        ref Mesh mesh = ref simulation.Shapes.GetShape<Mesh>(entry.Shape.Index);
        mesh.GetLocalChild(triangleIndex, out Triangle triangle);
        var result = TriangleEntry(triangle.A, triangle.B, triangle.C, new(installed.Pose.Position, installed.Pose.Orientation),
            centre, radius, halfCylinderLength, delta);
        lease.AssertCurrent();
        return result;
    }
}
