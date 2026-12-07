using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;
using StaticHandle = KhaozEngine.Physics.StaticHandle;
using BepuPhysics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics.Bepu;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal static partial class SupportEquivalenceRepresentedOracle
{
    internal static void AssertAnswer(SupportEquivalenceQueryAnchor q, BepuPhysicsWorld world, IPhysicsQueryLease lease)
    {
        var sim = world.SimulationForTests;
        Assert.Equal(1, sim.Statics.Count);
        ref var installed = ref sim.Statics[0];
        StaticHandle owner = new(0);
        var pose = new Pose(installed.Pose.Position, installed.Pose.Orientation);
        List<OracleFace> faces = [];
        IReadOnlyList<SupportFootprintCurvedProofOracle.InstalledPart> curved = [];
        if (q.Row.StartsWith("curved/", StringComparison.Ordinal))
            curved = SupportFootprintCurvedProofOracle.Installed(world, owner);
        else if (q.Row.StartsWith("mesh/", StringComparison.Ordinal))
            faces = SupportNeighborhoodOracle.InstalledMesh(world, owner);
        else if (installed.Shape.Type == default(Box).TypeId)
        {
            ref Box box = ref sim.Shapes.GetShape<Box>(installed.Shape.Index);
            faces = SupportNeighborhoodOracle.Box(owner, new(box.HalfWidth, box.HalfHeight, box.HalfLength), pose);
        }
        else faces = SupportNeighborhoodOracle.InstalledHull(world, owner);
        AssertAnswer(q, world, lease, faces, curved.Select(part => part.Tangent).ToArray());
    }
}
