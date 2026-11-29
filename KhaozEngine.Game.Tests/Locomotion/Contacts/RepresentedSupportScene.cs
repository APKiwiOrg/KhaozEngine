using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed class RepresentedSupportScene
{
    internal IReadOnlyList<OracleFace> Faces { get; }
    internal IReadOnlyList<OracleTangent> Tangents { get; }
    internal AuthoredSupportAddresses Addresses { get; }
    internal bool SortedEdges { get; }
    internal bool IsMesh { get; }

    RepresentedSupportScene(PhysicsShape authored, IReadOnlyList<OracleFace> faces, IReadOnlyList<OracleTangent> tangents,
        bool sortedEdges = false)
    {
        Faces = faces;
        Tangents = tangents;
        SortedEdges = sortedEdges;
        IsMesh = authored is TriangleMeshShape;
        Addresses = new(authored, this);
    }

    internal static RepresentedSupportScene Capture(IPhysicsWorld world, IPhysicsQueryLease lease, StaticHandle owner,
        PhysicsShape authored)
    {
        lease.AssertCurrent();
        if (!ReferenceEquals(lease.SourceWorld, world)) throw new ArgumentException("The read must own the fixture.");
        return world switch
        {
            BepuPhysicsWorld bepu => CaptureBepu(bepu, owner, authored),
            JoltPhysicsWorld jolt => CaptureJolt(jolt, owner, authored),
            _ => throw new ArgumentException("The backend has no fixture geometry export.", nameof(world)),
        };
    }

    static RepresentedSupportScene CaptureBepu(BepuPhysicsWorld world, StaticHandle owner, PhysicsShape authored)
    {
        if (authored is TriangleMeshShape) return new(authored, SupportNeighborhoodOracle.InstalledMesh(world, owner), []);
        if (authored is ConvexHullShape hull) return new(authored, SupportNeighborhoodOracle.InstalledHull(world, owner, authored: hull.Points), []);
        if (authored is not BoxShape) return new(authored, [], SupportNeighborhoodOracle.InstalledCurved(world, owner));

        var installed = world.StaticHandlesForTests[owner.Value];
        var simulation = world.SimulationForTests;
        simulation.Statics.GetDescription(installed.Handle, out var description);
        var box = simulation.Shapes.GetShape<BepuPhysics.Collidables.Box>(installed.Shape.Index);
        return new(authored, SupportNeighborhoodOracle.Box(owner, new(box.HalfWidth, box.HalfHeight, box.HalfLength),
            new(description.Pose.Position, description.Pose.Orientation)), []);
    }

    static RepresentedSupportScene CaptureJolt(JoltPhysicsWorld world, StaticHandle owner, PhysicsShape authored)
    {
        if (authored is BoxShape or ConvexHullShape or TriangleMeshShape)
            return new(authored, JoltFootprintOracle.CaptureUnderRead(world, owner).Select(face => face.Face).ToArray(), [], authored is ConvexHullShape);
        ulong shape = world.InstalledStatics[owner.Value].shape;
        var rows = world.CopyShapeLeaves(shape);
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
        return new(authored, [], tangents);
    }

    internal double Displacement(AuthoredSupportScene source)
    {
        if (Faces.Count > 0)
        {
            var a = source.Faces.SelectMany(face => face.Vertices).Distinct().ToArray();
            var b = Faces.SelectMany(face => face.Vertices).Distinct().ToArray();
            return Math.Max(Directed(a, b), Directed(b, a));
        }
        double maximum = 0;
        foreach (var represented in Tangents)
        {
            var original = source.Tangents.Single(tangent => tangent.ElementId == represented.ElementId);
            for (int end = -1; end <= 1; end++)
            {
                var a = original.Centre + original.Axis * (end * original.HalfLength);
                var b = represented.Centre + represented.Axis * (end * represented.HalfLength);
                maximum = Math.Max(maximum, (a - b).Length + Math.Abs(original.Radius - represented.Radius));
            }
        }
        return maximum;

        static double Directed(OracleVector[] from, OracleVector[] to) =>
            from.Max(point => to.Min(other => (point - other).Length));
    }
}
