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
}
