using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using BepuMesh = BepuPhysics.Collidables.Mesh;
using BepuSim = BepuPhysics.Simulation;
using KhaozEngine.Physics.Bepu;

namespace KhaozEngine.Tests.Movement;

internal static partial class CornerFeatureOracle
{
    internal static void AssertComplete(IPhysicsWorld view, BepuPhysicsWorld world, IPhysicsCapsuleFeatures features,
        IPhysicsQueryLease lease, StaticHandle target, CapsuleShape capsule, CapsuleFeatureResult result,
        CapsuleIncidentFace[] faces, CapsuleIncidentFace[] original, CapsuleFeatureKind kind,
        ExactVector axis, ExactVector geometry, ExactVector[] normals) =>
        AssertComplete(view, (IPhysicsWorld)world, features, lease, target, capsule, result,
            faces, original, kind, axis, geometry, normals);

    internal static void AssertInstalledMesh(BepuPhysicsWorld world, Pose pose, Triangle[] expected)
    {
        BepuSim simulation = world.SimulationForTests;
        int found = -1;
        for (int i = 0; i < simulation.Statics.Count; i++)
            if (simulation.Statics[i].Shape.Type == default(BepuMesh).TypeId)
            {
                Assert.Equal(-1, found);
                found = i;
            }
        Assert.True(found >= 0);
        ref var body = ref simulation.Statics[found];
        Assert.Equal(pose.Position, body.Pose.Position);
        Assert.Equal(pose.Orientation, body.Pose.Orientation);
        ref BepuMesh mesh = ref simulation.Shapes.GetShape<BepuMesh>(body.Shape.Index);
        Assert.Equal(Vector3.One, mesh.Scale);
        Assert.Equal(expected.Length, mesh.Triangles.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            ref var triangle = ref mesh.Triangles[i];
            Assert.Equal(expected[i].A, triangle.A);
            Assert.Equal(expected[i].B, triangle.B);
            Assert.Equal(expected[i].C, triangle.C);
        }
    }

    internal static void AssertInstalledCapacityMesh(BepuPhysicsWorld world, TriangleMeshShape source, int count)
    {
        BepuSim simulation = world.SimulationForTests;
        Assert.Equal(1, simulation.Statics.Count);
        ref var body = ref simulation.Statics[0];
        Assert.Equal(default(BepuMesh).TypeId, body.Shape.Type);
        Assert.Equal(Vector3.Zero, body.Pose.Position);
        Assert.Equal(Quaternion.Identity, body.Pose.Orientation);
        ref BepuMesh mesh = ref simulation.Shapes.GetShape<BepuMesh>(body.Shape.Index);
        Assert.Equal(Vector3.One, mesh.Scale);
        Assert.Equal(count, mesh.Triangles.Length);
        Assert.Equal(count, mesh.Tree.LeafCount);
        AssertTriangle(0, mesh.Triangles[0]);
        AssertTriangle(count - 1, mesh.Triangles[count - 1]);

        void AssertTriangle(int index, BepuPhysics.Collidables.Triangle triangle)
        {
            int first = index * 3;
            Assert.Equal(source.Vertices[source.Indices[first]], triangle.A);
            Assert.Equal(source.Vertices[source.Indices[first + 1]], triangle.B);
            Assert.Equal(source.Vertices[source.Indices[first + 2]], triangle.C);
        }
    }
}
