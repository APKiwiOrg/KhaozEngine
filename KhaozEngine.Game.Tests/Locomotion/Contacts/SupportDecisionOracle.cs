using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;
using Bounds = KhaozEngine.Tests.Physics.SupportFootprintExactOracle.Bounds;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal static class SupportDecisionOracle
{
    internal readonly record struct Audit(CapsuleFeatureStatus Expected, CapsuleFeatureStatus Actual, string? NumericFailure);

    internal static Audit Check(SupportEquivalenceQueryAnchor question, AuthoredSupportScene scene,
        IPhysicsWorld world, IPhysicsQueryLease lease, StaticHandle owner, bool mesh)
    {
        var probe = new CapsuleShape(question.Radius, question.Length);
        V centre = V.From(question.Pose.Position), offset = V.UnitY * R.From(question.Length / 2d);
        R radius = R.From(question.Radius), band = R.From(question.Band);
        if (question.TargetId.HasValue)
        {
            var incident = new CapsuleIncidentFace[256];
            var result = ((IPhysicsCapsuleFeatures)world).QueryCapsuleFeature(lease, owner, probe,
                question.Pose, question.Band, incident, QueryFilter.StaticsOnly);
            var geometry = scene.Faces.Select(face => ReadFace(face, centre - offset, centre + offset)).ToArray();
            return Feature(geometry, radius, band, mesh, result, incident);
        }
        var elements = new SupportElement[256];
        var joins = new ulong[1024];
        var receiver = (IPhysicsSupportNeighborhood)world;
        var observed = receiver.QuerySupportNeighborhood(lease, probe, question.Pose, question.Band, elements,
            joins, QueryFilter.StaticsOnly);
        if (scene.Tangents.Count > 0)
            return Curved(question, scene.Tangents, receiver, lease, observed, elements, joins);
        var faces = scene.Faces.Select(face => ReadFace(face, centre - offset, centre + offset)).ToArray();
        return Neighborhood(question, scene.Faces, faces, receiver, lease, radius, band, observed, elements, joins);
    }

    static R Min(R a, R b) => a < b ? a : b;

    static Audit Curved(SupportEquivalenceQueryAnchor question, IReadOnlyList<OracleTangent> geometry,
        IPhysicsSupportNeighborhood receiver, IPhysicsQueryLease lease, SupportNeighborhoodResult result,
        SupportElement[] elements, ulong[] joins)
    {
        var centre = OracleVector.From(question.Pose.Position);
        var half = new OracleVector(0, question.Length * 0.5, 0);
        var contacts = geometry.ToDictionary(tangent => tangent.ElementId,
            tangent => SupportNeighborhoodOracle.TangentContact(tangent, centre - half, centre + half));
        if (result.Status != CapsuleFeatureStatus.Complete)
            return new(CapsuleFeatureStatus.Complete, result.Status, null);
        foreach (var element in elements.AsSpan(0, result.Elements))
        {
            if (!contacts.TryGetValue(element.AuthoredElementId, out var hit) ||
                (OracleVector.From(element.Witness) - hit.Witness).Length > element.PositionErrorMetres ||
                (OracleVector.From(element.Normal) - hit.Normal).Length > element.NormalError ||
                hit.Distance - question.Radius < element.SeparationLower ||
                hit.Distance - question.Radius > element.SeparationUpper)
                return new(CapsuleFeatureStatus.Complete, result.Status, $"curved element {element.AuthoredElementId}");
        }
        var contributions = new SupportContribution[256];
        foreach (float slope in new[] { question.Slope, question.AlternateSlope })
        {
            int count = SupportCertification.CertifyNeighborhood(receiver, lease, result, elements, joins,
                question.Axis, slope, contributions);
            for (int i = 0; i < count; i++)
            {
                if (contributions[i].Kind == CertifiedSupportKind.Refused) continue;
                var hit = contacts[elements[i].AuthoredElementId];
                var n = hit.Normal;
                var w = hit.Witness;
                double height = w.Y + (n.X * (w.X - question.Axis.X) + n.Z * (w.Z - question.Axis.Y)) / n.Y;
                if (Math.Min(height, w.Y) < contributions[i].Lower || Math.Min(height, w.Y) > contributions[i].Upper)
                    return new(CapsuleFeatureStatus.Complete, result.Status, $"curved contribution {elements[i].AuthoredElementId}");
            }
        }
        return new(CapsuleFeatureStatus.Complete, result.Status, null);
    }

    static Audit Neighborhood(SupportEquivalenceQueryAnchor question, IReadOnlyList<OracleFace> polygons,
        FaceDistance[] faces, IPhysicsSupportNeighborhood receiver, IPhysicsQueryLease lease, R radius, R band,
        SupportNeighborhoodResult observed, SupportElement[] elements, ulong[] joins)
    {
        var required = faces.Where(face =>
            face.Matches.Any(pair => Front(pair, face, band) && pair.Distance <= (radius + band).Square())).ToArray();
        CapsuleFeatureStatus status = required.Length <= elements.Length
            ? CapsuleFeatureStatus.Complete : CapsuleFeatureStatus.CapacityExceeded;
        if (observed.Status != CapsuleFeatureStatus.Complete)
            return new(status, observed.Status, null);
        string? failure = null;
        var map = faces.ToDictionary(face => face.Identity);
        foreach (var element in elements.AsSpan(0, observed.Elements))
        {
            if (!map.TryGetValue(element.AuthoredElementId, out var face))
            {
                failure ??= $"unknown authored element {element.AuthoredElementId}";
                continue;
            }
            if (!WithinNormal(element.Normal, element.NormalError, face.Normal) ||
                !face.Matches.Any(pair => Within(element.Witness, element.PositionErrorMetres, pair.Geometry) &&
                    WithinSeparation(element.SeparationLower, element.SeparationUpper, pair.Distance, radius)))
                failure ??= $"element {element.AuthoredElementId} misses its enclosure";
        }
        if (observed.Elements != required.Length)
            failure ??= $"expected {required.Length} authored members, observed {observed.Elements}";

        var contributions = new SupportContribution[SupportNeighborhoodResult.MaximumElements];
        var sourceNormals = new Dictionary<int, V>();
        foreach (var face in faces) sourceNormals.Add(face.Identity, face.Normal);
        var polygonMap = polygons.ToDictionary(face => face.ElementId);
        foreach (float slope in new[] { question.Slope, question.AlternateSlope })
        {
            int count = SupportCertification.CertifyNeighborhood(receiver, lease, observed, elements, joins,
                question.Axis, slope, contributions);
            for (int i = 0; i < count; i++)
            {
                var contribution = contributions[i];
                if (contribution.Kind == CertifiedSupportKind.Refused) continue;
                int id = elements[i].AuthoredElementId;
                if (!polygonMap.TryGetValue(id, out var face) || !sourceNormals.TryGetValue(id, out var normal) ||
                    normal.Y <= R.Zero) continue;
                var heights = new List<(R Height, int Row)> { (SupportFootprintExactOracle.Plane(face,
                    question.Axis.X, question.Axis.Y).Lower, i) };
                for (int j = 0; j < observed.Elements; j++)
                {
                    if (j == i || !polygonMap.TryGetValue(elements[j].AuthoredElementId, out var other)) continue;
                    var n = sourceNormals[other.ElementId];
                    if (n.Y <= R.Zero) continue;
                    bool walkable = n.Y.Square() >= R.From(slope).Square() * n.LengthSquared;
                    if (walkable != (contribution.Kind == CertifiedSupportKind.Walkable) ||
                        !SupportFootprintOracle.Joined(face, other, question.Band)) continue;
                    heights.Add((SupportFootprintExactOracle.Plane(other, question.Axis.X, question.Axis.Y).Lower, j));
                }
                R plane = heights.Select(row => row.Height).Aggregate(Min);
                var witnesses = map[id].Matches;
                if (!witnesses.Any(pair => Within(contribution.Witness, elements[i].PositionErrorMetres, pair.Geometry) &&
                    R.From(contribution.Lower) <= Min(plane, pair.Geometry.Y) &&
                    R.From(contribution.Upper) >= Min(plane, pair.Geometry.Y)) ||
                    !heights.Any(row => row.Height == plane && WithinNormal(contribution.Normal,
                        elements[row.Row].NormalError, sourceNormals[elements[row.Row].AuthoredElementId])))
                    failure ??= $"contribution {id} at slope {slope:R} misses its enclosure";
            }
        }
        return new(status, observed.Status, failure);
    }

    static Audit Feature(FaceDistance[] faces, R radius, R band, bool mesh, CapsuleFeatureResult observed,
        CapsuleIncidentFace[] incident)
    {
        var contacts = faces.SelectMany(face => face.Matches.Where(pair => !mesh || Front(pair, face, R.Zero)))
            .Where(pair => pair.Distance <= (radius + band).Square()).Distinct().ToArray();
        R least = contacts.Length == 0 ? R.Zero : contacts.Select(pair => pair.Distance).Aggregate(Min);
        var first = contacts.Where(pair => pair.Distance == least).ToArray();
        CapsuleFeatureStatus status = contacts.Length == 0 ? CapsuleFeatureStatus.NoFeature :
            first.Length > 1 ? CapsuleFeatureStatus.Ambiguous :
            least == R.Zero || least < (radius - band).Square() ? CapsuleFeatureStatus.Unresolved : CapsuleFeatureStatus.Complete;
        if (observed.Status != CapsuleFeatureStatus.Complete)
            return new(status, observed.Status, null);
        if (first.Length == 0) return new(status, observed.Status, "no authored witness in the contact band");
        bool Encloses(Pair hit) => Within(observed.AxisPoint, observed.PositionErrorMetres, hit.Axis) &&
            Within(observed.GeometryPoint, observed.PositionErrorMetres, hit.Geometry) &&
            WithinNormal(observed.SeparationNormal, observed.NormalError, hit.Axis - hit.Geometry) &&
            WithinSeparation(observed.SeparationLower, observed.SeparationUpper, hit.Distance, radius);
        if (!first.Any(Encloses))
            return new(status, observed.Status, "closest witness misses its stated enclosure");
        var expected = faces.Where(face => first.Any(hit => face.Contains(hit.Geometry))).Select(face => face.Identity)
            .Order().ToArray();
        if (!expected.SequenceEqual(incident.Take(observed.Written).Select(face => face.AuthoredFaceId).Order()))
            return new(status, observed.Status, "incident authored faces differ");
        string? failure = incident.Take(observed.Written).All(face =>
            WithinNormal(face.Normal, face.NormalError, faces.Single(candidate => candidate.Identity == face.AuthoredFaceId).Normal))
            ? null : "incident normal misses its stated enclosure";
        return new(status, observed.Status, failure);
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
