using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Movement;

public class RebasedProofPlacementWorkTests
{
    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void WarmRebaseReusesTheAdmittedBoxAndMeshGeometry(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        var box = world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        var mesh = world.AddStatic(new TriangleMeshShape(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitZ], [0, 1, 2]), Pose.At(new(3, 1, 0)));
        var rotated = world.AddStatic(new BoxShape(new(1, 0.5f, 0.75f)),
            new Pose(new(6, 1, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.75f)));
        world.Step(1f / 60f);
        Vector3 origin = new(8, 10, -16);

        if (world is JoltPhysicsWorld jolt)
        {
            var work = jolt.RebaseWithWorkForTests(origin);
            Assert.Equal(0, work.FullPlacements);
            Assert.Equal(0, work.InventoryLeaves);
        }
        else
            world.Rebase(origin);

        var features = (IPhysicsCapsuleFeatures)world;
        var faces = new CapsuleIncidentFace[16];
        var capsule = new CapsuleShape(0.25f, 0.5f);
        using (var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease())
        {
            AssertComplete(lease, box, new(0, 1.5f, 0));
            AssertComplete(lease, mesh, new(3.25f, 1.5f, 0.25f));
        }
        Assert.True(world.Raycast(new Vector3(6, 3, 0) - origin, -Vector3.UnitY, 2, out var hit));
        Assert.Equal(rotated, hit.Body);
        Assert.Equal(1.5f, hit.Point.Y + origin.Y);

        var added = world.AddStatic(new BoxShape(Vector3.One), Pose.At(new Vector3(10, 0, 0) - origin));
        world.Rebase(Vector3.Zero);
        using (var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease())
            AssertComplete(lease, added, new(10, 1.5f, 0));

        void AssertComplete(IPhysicsQueryLease lease, StaticHandle handle, Vector3 point)
        {
            var localProbe = point - lease.Origin;
            var result = features.QueryCapsuleFeature(lease, handle, capsule, Pose.At(localProbe), 0.01f, faces);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.Equal(localProbe - new Vector3(0, 0.5f, 0), result.GeometryPoint);
        }
    }
}
