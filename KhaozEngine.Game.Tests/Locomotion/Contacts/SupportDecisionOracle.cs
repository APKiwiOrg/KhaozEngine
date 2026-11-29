using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;
using Bounds = KhaozEngine.Tests.Physics.SupportFootprintExactOracle.Bounds;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal static class SupportDecisionOracle
{
    internal static string Compare(SupportEquivalenceQueryAnchor question, SupportEquivalenceQueryAnchors.Scene scene,
        IPhysicsQueryLease candidateLease)
    {
        var owner = new StaticHandle(0);
        var candidateOwner = scene.CandidateHandle!.Value;
        var candidate = (JoltPhysicsWorld)scene.Receiver;
        using var read = scene.Control.AcquireQueryReadLease();
        List<OracleFace>? controlFaces = scene.AuthoredShape switch
        {
            BoxShape box => SupportNeighborhoodOracle.Box(owner, box.HalfExtents, scene.AuthoredPose),
            ConvexHullShape => SupportNeighborhoodOracle.InstalledHull(scene.Control, owner),
            TriangleMeshShape => SupportNeighborhoodOracle.InstalledMesh(scene.Control, owner),
            _ => null,
        };
        if (controlFaces is null)
            return CurvedDecision(question, scene, read, candidate, candidateLease);
        var candidateFaces = JoltFootprintOracle.CaptureUnderRead(candidate, candidateOwner).Select(face => face.Face).ToArray();
        bool mesh = scene.AuthoredShape is TriangleMeshShape;
        string Check(IPhysicsWorld world, IPhysicsQueryLease lease, StaticHandle target, IReadOnlyList<OracleFace> faces)
        {
            var probe = new CapsuleShape(question.Radius, question.Length);
            V centre = V.From(question.Pose.Position), offset = V.UnitY * R.From(question.Length / 2d);
            R radius = R.From(question.Radius), band = R.From(question.Band);
            var geometry = faces.Select(face => ReadFace(face, centre - offset, centre + offset)).ToArray();
            if (question.TargetId.HasValue)
            {
                var incident = new CapsuleIncidentFace[256];
                var result = ((IPhysicsCapsuleFeatures)world).QueryCapsuleFeature(lease, target, probe,
                    question.Pose, question.Band, incident, QueryFilter.StaticsOnly);
                return Feature(geometry, radius, band, mesh, result, incident);
            }
            var elements = new SupportElement[256];
            var joins = new ulong[1024];
            var observed = ((IPhysicsSupportNeighborhood)world).QuerySupportNeighborhood(lease, probe,
                question.Pose, question.Band, elements, joins, QueryFilter.StaticsOnly);
            return Neighborhood(geometry, radius, band, observed, elements);
        }
        return $"Bepu {Check(scene.Control, read, owner, controlFaces)} | Jolt {Check(candidate, candidateLease, candidateOwner, candidateFaces)}";
    }

    static R Min(R a, R b) => a < b ? a : b;

    static string CurvedDecision(SupportEquivalenceQueryAnchor question, SupportEquivalenceQueryAnchors.Scene scene,
        IPhysicsQueryLease controlLease, JoltPhysicsWorld world, IPhysicsQueryLease candidateLease)
    {
        StaticHandle owner = scene.CandidateHandle!.Value;
        ulong shape = world.InstalledStatics[owner.Value].shape;
        var rows = world.CopyShapeLeaves(shape);
        var tangents = new List<OracleTangent>();
        foreach (var placed in world.CopyLiveLeafBounds().Where(row => row.logical_id == (ulong)owner.Value))
        {
            var leaf = rows[placed.leaf_id];
            var quaternion = new Quaternion(placed.pose.orientation.x, placed.pose.orientation.y,
                placed.pose.orientation.z, placed.pose.orientation.w);
            var frame = JoltRepresented(quaternion);
            var centre = new OracleVector(placed.pose.position.x, placed.pose.position.y, placed.pose.position.z);
            var axis = new OracleVector(SupportFootprintExactOracle.AsDouble(frame.Y.X),
                SupportFootprintExactOracle.AsDouble(frame.Y.Y), SupportFootprintExactOracle.AsDouble(frame.Y.Z)).Unit;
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

        string Check(IPhysicsWorld receiver, IPhysicsQueryLease lease, IReadOnlyList<OracleTangent> geometry)
        {
            var elements = new SupportElement[256];
            var joins = new ulong[1024];
            var probe = new CapsuleShape(question.Radius, question.Length);
            var result = ((IPhysicsSupportNeighborhood)receiver).QuerySupportNeighborhood(lease, probe,
                question.Pose, question.Band, elements, joins, QueryFilter.StaticsOnly);
            var centre = OracleVector.From(question.Pose.Position);
            var half = new OracleVector(0, question.Length * 0.5, 0);
            if (result.Status != CapsuleFeatureStatus.Complete)
                return $"refused {result.Status} (curved source cannot prove the refusal independently)";
            try
            {
                SupportNeighborhoodOracle.AssertTangentsMatch(elements.AsSpan(0, result.Elements), geometry,
                    centre - half, centre + half, question.Radius, question.Band);
                foreach (var element in elements.AsSpan(0, result.Elements))
                {
                    var part = geometry.Single(row => row.ElementId == element.ElementId);
                    var witness = SupportNeighborhoodOracle.TangentContact(part, centre - half, centre + half);
                    if ((OracleVector.From(element.Witness) - witness.Witness).Length > element.PositionErrorMetres ||
                        (OracleVector.From(element.Normal) - witness.Normal).Length > element.NormalError)
                        return $"differs (curved element {element.ElementId} misses its stated enclosure)";
                }
                return "agrees";
            }
            catch (Xunit.Sdk.XunitException exception)
            {
                return $"differs ({exception.Message.ReplaceLineEndings(" ")})";
            }
        }
        return $"Bepu {Check(scene.Control, controlLease, SupportNeighborhoodOracle.InstalledCurved(scene.Control, new(0)))} | " +
            $"Jolt {Check(world, candidateLease, tangents)}";
    }

    static string Neighborhood(FaceDistance[] faces, R radius, R band, SupportNeighborhoodResult observed,
        SupportElement[] elements)
    {
        var required = faces.Where(face =>
            face.Matches.Any(pair => Front(pair, face, band) && pair.Distance <= (radius + band).Square())).ToArray();
        CapsuleFeatureStatus status = required.Length <= elements.Length
            ? CapsuleFeatureStatus.Complete : CapsuleFeatureStatus.CapacityExceeded;
        if (observed.Status != status)
            return $"differs (expected {status} with {required.Length}, observed {observed.Status})";
        if (status == CapsuleFeatureStatus.CapacityExceeded)
            return observed.RequiredElements == required.Length ? "agrees" : $"differs (expected {required.Length} members)";
        if (observed.Elements != required.Length)
            return $"differs (expected {required.Length} members, observed {observed.Elements})";
        var map = required.ToDictionary(face => face.Identity);
        foreach (var element in elements.AsSpan(0, observed.Elements))
        {
            if (!map.Remove(element.ElementId, out var face))
                return $"differs (unexpected element {element.ElementId})";
            if (!WithinNormal(element.Normal, element.NormalError, face.Normal) ||
                !face.Matches.Any(pair => Within(element.Witness, element.PositionErrorMetres, pair.Geometry) &&
                    WithinSeparation(element.SeparationLower, element.SeparationUpper, pair.Distance, radius)))
                return $"differs (element {element.ElementId} misses its stated enclosure)";
        }
        return "agrees";
    }

    static string Feature(FaceDistance[] faces, R radius, R band, bool mesh, CapsuleFeatureResult observed,
        CapsuleIncidentFace[] incident)
    {
        var contacts = faces.SelectMany(face => face.Matches.Where(pair => !mesh || Front(pair, face, R.Zero)))
            .Where(pair => pair.Distance <= (radius + band).Square()).Distinct().ToArray();
        R least = contacts.Length == 0 ? R.Zero : contacts.Select(pair => pair.Distance).Aggregate(Min);
        var first = contacts.Where(pair => pair.Distance == least).ToArray();
        CapsuleFeatureStatus status = contacts.Length == 0 ? CapsuleFeatureStatus.NoFeature :
            first.Length > 1 ? CapsuleFeatureStatus.Ambiguous :
            least == R.Zero || least < (radius - band).Square() ? CapsuleFeatureStatus.Unresolved : CapsuleFeatureStatus.Complete;
        if (observed.Status != status)
            return $"differs (expected {status}, observed {observed.Status})";
        if (status != CapsuleFeatureStatus.Complete) return "agrees";
        var hit = first[0];
        var errors = new List<string>();
        if (!Within(observed.AxisPoint, observed.PositionErrorMetres, hit.Axis)) errors.Add("axis point");
        if (!Within(observed.GeometryPoint, observed.PositionErrorMetres, hit.Geometry)) errors.Add("geometry point");
        if (!WithinNormal(observed.SeparationNormal, observed.NormalError, hit.Axis - hit.Geometry)) errors.Add("separation normal");
        if (!WithinSeparation(observed.SeparationLower, observed.SeparationUpper, hit.Distance, radius)) errors.Add("separation interval");
        if (errors.Count != 0)
            return $"eligibility agrees, enclosure differs ({string.Join(", ", errors)})";
        var expected = faces.Where(face => face.Contains(hit.Geometry)).Select(face => face.Identity).Order().ToArray();
        if (!expected.SequenceEqual(incident.Take(observed.Written).Select(face => face.FaceId).Order()))
            return "differs (incident features)";
        return incident.Take(observed.Written).All(face =>
            WithinNormal(face.Normal, face.NormalError, faces.Single(candidate => candidate.Identity == face.FaceId).Normal))
            ? "agrees" : "differs (incident normal misses its stated enclosure)";
    }

    static bool Front(Pair pair, FaceDistance face, R band)
    {
        R side = V.Dot(face.Normal, pair.Axis - face.Vertices[0]);
        return side >= R.Zero || side.Square() <= band.Square() * face.Normal.LengthSquared;
    }

    static FaceDistance ReadFace(OracleFace face, V start, V end)
    {
        V[] vertices = SupportFootprintExactOracle.Vertices(face);
        V axis = end - start, normal = SupportFootprintExactOracle.Normal(vertices);
        var pairs = new HashSet<Pair>();
        for (int i = 0; i < vertices.Length; i++)
        {
            V a = vertices[i], b = vertices[(i + 1) % vertices.Length], edge = b - a;
            pairs.Add(new(start, ProjectSegment(start, a, b)));
            pairs.Add(new(end, ProjectSegment(end, a, b)));
            pairs.Add(new(ProjectSegment(a, start, end), a));
            V delta = start - a;
            R aa = axis.LengthSquared, ee = edge.LengthSquared, ae = V.Dot(axis, edge);
            R ad = V.Dot(axis, delta), ed = V.Dot(edge, delta), determinant = aa * ee - ae.Square();
            if (determinant <= R.Zero) continue;
            R t = (ae * ed - ee * ad) / determinant, u = (aa * ed - ae * ad) / determinant;
            if (Closed(t) && Closed(u)) pairs.Add(new(start + axis * t, a + edge * u));
        }
        var faceDistance = new FaceDistance(face.ElementId, vertices, normal, []);
        foreach (V endpoint in new[] { start, end })
        {
            var projected = endpoint - normal * (V.Dot(normal, endpoint - vertices[0]) / normal.LengthSquared);
            if (faceDistance.Contains(projected)) pairs.Add(new(endpoint, projected));
        }
        R denominator = V.Dot(normal, axis);
        if (denominator != R.Zero)
        {
            R t = V.Dot(normal, vertices[0] - start) / denominator;
            V crossing = start + axis * t;
            if (Closed(t) && faceDistance.Contains(crossing)) pairs.Add(new(crossing, crossing));
        }
        R min = pairs.Select(pair => pair.Distance).Aggregate(Min);
        return faceDistance with { Matches = pairs.Where(pair => pair.Distance == min).ToArray() };
    }

    static V ProjectSegment(V point, V a, V b)
    {
        V direction = b - a;
        if (direction.LengthSquared == R.Zero) return a;
        R t = V.Dot(point - a, direction) / direction.LengthSquared;
        return t <= R.Zero ? a : t >= R.One ? b : a + direction * t;
    }

    static bool Closed(R value) => value >= R.Zero && value <= R.One;

    static bool Within(Vector3 rounded, float error, V reference) =>
        (V.From(rounded) - reference).LengthSquared <= R.From(error).Square();

    static bool WithinNormal(Vector3 rounded, float error, V reference)
    {
        var norm = Bounds.Root(reference.LengthSquared);
        if (norm.Lower <= R.Zero) return false;
        R Component(float actual, R expected)
        {
            var delta = (Bounds)R.From(actual) - (Bounds)expected / norm;
            return delta.Lower.Square() > delta.Upper.Square() ? delta.Lower.Square() : delta.Upper.Square();
        }
        return Component(rounded.X, reference.X) + Component(rounded.Y, reference.Y) +
            Component(rounded.Z, reference.Z) <= R.From(error).Square();
    }

    static bool WithinSeparation(double lower, double upper, R squared, R radius)
    {
        var exact = Bounds.Root(squared) - (Bounds)radius;
        return R.From(lower) <= exact.Lower && R.From(upper) >= exact.Upper;
    }

    readonly record struct Pair(V Axis, V Geometry)
    {
        internal R Distance => (Axis - Geometry).LengthSquared;
    }

    sealed record FaceDistance(int Identity, V[] Vertices, V Normal, Pair[] Matches)
    {
        internal bool Contains(V point)
        {
            if (V.Dot(point - Vertices[0], Normal) != R.Zero) return false;
            for (int i = 0; i < Vertices.Length; i++)
            {
                V a = Vertices[i], b = Vertices[(i + 1) % Vertices.Length];
                if (V.Dot(Normal, V.Cross(b - a, point - a)) < R.Zero) return false;
            }
            return true;
        }
    }
}
