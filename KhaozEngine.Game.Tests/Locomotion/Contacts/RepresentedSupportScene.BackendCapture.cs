using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed partial class RepresentedSupportScene
{
    internal static RepresentedSupportScene Capture(IPhysicsWorld world, IPhysicsQueryLease lease, StaticHandle owner,
        PhysicsShape authored, Pose pose)
    {
        lease.AssertCurrent();
        if (!ReferenceEquals(lease.SourceWorld, world)) throw new ArgumentException("The read must own the fixture.");
        return world switch
        {
            BepuPhysicsWorld bepu => CaptureBepu(bepu, owner, authored, pose),
            JoltPhysicsWorld jolt => CaptureJolt(jolt, owner, authored, pose),
            _ => throw new ArgumentException("The backend has no fixture geometry export.", nameof(world)),
        };
    }

    static RepresentedSupportScene CaptureBepu(BepuPhysicsWorld world, StaticHandle owner, PhysicsShape authored, Pose pose)
    {
        if (authored is TriangleMeshShape) return new(authored, pose, SupportNeighborhoodOracle.InstalledMesh(world, owner), []);
        if (authored is ConvexHullShape hull)
            return new(authored, pose, SupportNeighborhoodOracle.InstalledHull(world, owner, authored: hull.Points), []);
        if (authored is not BoxShape) return new(authored, pose, [], SupportNeighborhoodOracle.InstalledCurved(world, owner));

        var installed = world.StaticHandlesForTests[owner.Value];
        var simulation = world.SimulationForTests;
        simulation.Statics.GetDescription(installed.Handle, out var description);
        var box = simulation.Shapes.GetShape<BepuPhysics.Collidables.Box>(installed.Shape.Index);
        return new(authored, pose, SupportNeighborhoodOracle.Box(owner, new(box.HalfWidth, box.HalfHeight, box.HalfLength),
            new(description.Pose.Position, description.Pose.Orientation)), []);
    }

    static RepresentedSupportScene CaptureJolt(JoltPhysicsWorld world, StaticHandle owner, PhysicsShape authored, Pose pose)
    {
        ulong shape = world.InstalledStatics[owner.Value].shape;
        var rows = world.CopyShapeLeaves(shape);
        khaoz_shape_kind? solid = authored switch
        {
            BoxShape => khaoz_shape_kind.KHAOZ_SHAPE_BOX,
            ConvexHullShape => khaoz_shape_kind.KHAOZ_SHAPE_HULL,
            TriangleMeshShape => khaoz_shape_kind.KHAOZ_SHAPE_MESH,
            _ => null,
        };
        if (solid is { } kind)
        {
            Assert.Equal(new[] { (uint)kind }, rows.Select(row => row.kind));
            var faces = JoltFootprintOracle.CaptureUnderRead(world, owner).Select(face => face.Face).ToArray();
            return authored is ConvexHullShape hull ? FromJoltHull(hull, pose, faces) : new(authored, pose, faces, []);
        }
        var tangents = new List<OracleTangent>();
        foreach (var placed in world.CopyLiveLeafBounds().Where(row => row.logical_id == (ulong)owner.Value))
        {
            var leaf = rows[placed.leaf_id];
            var quaternion = new Quaternion(placed.pose.orientation.x, placed.pose.orientation.y,
                placed.pose.orientation.z, placed.pose.orientation.w);
            V y = JoltRepresented(quaternion).Y;
            var centre = new OracleVector(placed.pose.position.x, placed.pose.position.y, placed.pose.position.z);
            var axis = new OracleVector(SupportFootprintExactOracle.AsDouble(y.X),
                SupportFootprintExactOracle.AsDouble(y.Y), SupportFootprintExactOracle.AsDouble(y.Z)).Unit;
            int id = checked((int)placed.leaf_id * 256);
            double radius = leaf.parameters.x, half = leaf.parameters.y * 0.5;
            if (leaf.kind == (uint)khaoz_shape_kind.KHAOZ_SHAPE_CYLINDER)
            {
                tangents.Add(new(owner, id, OracleSurface.CylinderSide, centre, axis, radius, half));
                tangents.Add(new(owner, id + 1, OracleSurface.CylinderTop, centre, axis, radius, half));
                tangents.Add(new(owner, id + 2, OracleSurface.CylinderBottom, centre, axis, radius, half));
            }
            else
            {
                if (leaf.kind == (uint)khaoz_shape_kind.KHAOZ_SHAPE_SPHERE) half = 0;
                tangents.Add(new(owner, id, OracleSurface.Round, centre, axis, radius, half));
            }
        }
        return new(authored, pose, [], tangents);
    }
}
