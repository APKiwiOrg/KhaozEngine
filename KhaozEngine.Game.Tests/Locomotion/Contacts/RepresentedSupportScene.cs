using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed class RepresentedSupportScene
{
    internal IReadOnlyList<OracleFace> Faces { get; }
    internal IReadOnlyList<OracleTangent> Tangents { get; }
    internal AuthoredSupportAddresses Addresses { get; }
    internal bool SortedEdges { get; }
    internal bool IsMesh { get; }

    /// <summary>Why this capture cannot stand for the authored shape, or null when geometry authenticates it.</summary>
    internal string? Fault { get; }

    RepresentedSupportScene(PhysicsShape authored, Pose pose, IReadOnlyList<OracleFace> faces,
        IReadOnlyList<OracleTangent> tangents, bool sortedEdges = false, string? fault = null)
    {
        Faces = faces;
        Tangents = tangents;
        SortedEdges = sortedEdges;
        IsMesh = authored is TriangleMeshShape;
        Addresses = new(authored, pose, this);
        if (authored is BoxShape or ConvexHullShape && !Closed(faces)) fault ??= "represented faces do not close a solid";
        Fault = fault ?? Addresses.Fault;
    }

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

    /// <summary>A scene over supplied geometry, so a control can relabel slots without touching positions.</summary>
    internal static RepresentedSupportScene FromGeometry(PhysicsShape authored, Pose pose,
        IReadOnlyList<OracleFace> faces, IReadOnlyList<OracleTangent> tangents) => new(authored, pose, faces, tangents);

    /// <summary>Replaces exported hull corner IDs with the authored points their positions reach and faults any disagreement.</summary>
    internal static RepresentedSupportScene FromJoltHull(ConvexHullShape authored, Pose pose,
        IReadOnlyList<OracleFace> exported)
    {
        V[] source = AuthoredGeometryMatch.WorldPoints(authored, pose);
        int[][] corners = exported.Select(face => SupportFootprintExactOracle.Vertices(face)
            .Select(point => AuthoredGeometryMatch.Nearest(point, source)).ToArray()).ToArray();
        string? fault = null;
        for (int i = 0; i < exported.Count; i++)
            if (!corners[i].SequenceEqual(exported[i].CornerSlots!))
                fault ??= $"exported corner IDs of face {exported[i].ElementId} differ from the authored points at their positions";
        int[] ranked = Enumerable.Range(0, exported.Count).ToArray();
        int[][] keys = corners.Select(loop => loop.Order().ToArray()).ToArray();
        Array.Sort(ranked, (a, b) => keys[a].AsSpan().SequenceCompareTo(keys[b]));
        for (int rank = 0; rank < ranked.Length; rank++)
            if (exported[ranked[rank]].ElementId != rank)
                fault ??= $"face slot {exported[ranked[rank]].ElementId} does not rank its authored corners";
        return new(authored, pose, exported.Select((face, i) => face with { CornerSlots = corners[i] }).ToArray(), [],
            sortedEdges: true, fault);
    }

    static bool Closed(IReadOnlyList<OracleFace> faces)
    {
        var directed = new HashSet<(V, V)>();
        foreach (var face in faces)
        {
            V[] loop = SupportFootprintExactOracle.Vertices(face);
            for (int i = 0; i < loop.Length; i++)
                if (!directed.Add((loop[i], loop[(i + 1) % loop.Length]))) return false;
        }
        return directed.Count > 0 && directed.All(edge => directed.Contains((edge.Item2, edge.Item1)));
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
            maximum = Math.Max(maximum, source.Tangents.Where(tangent => tangent.Surface == represented.Surface)
                .Select(original => Apart(original, represented)).DefaultIfEmpty(double.PositiveInfinity).Min());
        return maximum;

        static double Directed(OracleVector[] from, OracleVector[] to) =>
            from.Max(point => to.Min(other => (point - other).Length));

        static double Apart(OracleTangent original, OracleTangent represented)
        {
            double apart = 0;
            for (int end = -1; end <= 1; end++)
            {
                var a = original.Centre + original.Axis * (end * original.HalfLength);
                var b = represented.Centre + represented.Axis * (end * represented.HalfLength);
                apart = Math.Max(apart, (a - b).Length + Math.Abs(original.Radius - represented.Radius));
            }
            return apart;
        }
    }
}
