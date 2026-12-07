using System;
using System.Numerics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;
using BepuSim = BepuPhysics.Simulation;

namespace KhaozEngine.Tests.Physics;

internal static partial class CertifiedGeneralSweepFixture
{
    internal static StaticHandle AddOverFaceCapHull(BepuPhysicsWorld world, Pose pose)
    {
        StaticHandle handle = AddOverFaceCapHull((IPhysicsWorld)world, pose);
        var shapes = Sim(world).Shapes;
        var root = Static(world, handle).Shape;
        var leaf = shapes.GetShape<Compound>(root.Index).Children[0].ShapeIndex;
        Assert.Equal(257, shapes.GetShape<ConvexHull>(leaf.Index).FaceToVertexIndicesStart.Length);
        return handle;
    }

    internal static CapsuleSweepResult Read(BepuPhysicsWorld world, Vector3 centre, Vector3 delta,
        float radius = 0.25f, float length = 1f, QueryFilter filter = default,
        bool useDimensions = false, StaticHandle[]? exclusions = null) =>
        Read((IPhysicsWorld)world, centre, delta, radius, length, filter, useDimensions, exclusions);

    internal static BepuSim Sim(BepuPhysicsWorld world) => world.SimulationForTests;
    internal static (BepuPhysics.StaticHandle Handle, TypedIndex Shape) Static(BepuPhysicsWorld world, StaticHandle handle) =>
        world.StaticHandlesForTests[handle.Value];

    internal static void Mutate(BepuPhysicsWorld world, Action<BepuSim> mutation, int? changedStatic = null) =>
        world.MutateForTests(mutation, changedStatic);

    internal static StaticHandle Install(BepuPhysicsWorld world, BoxShape shape, Pose pose,
        Action<BepuSim, BepuPhysics.StaticHandle> beforePublication) =>
        world.InstallForTests(shape, pose, beforePublication);
}
