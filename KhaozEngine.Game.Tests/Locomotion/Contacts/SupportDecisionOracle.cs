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

    internal static readonly CapsuleIncidentFace UntouchedFace = new(-1, default, 0, default);
    static readonly SupportElement UntouchedElement = new(new(-1), default, -1, default, 0, default, 0, 0, 0);
    const ulong UntouchedJoin = 0xA5A5A5A5A5A5A5A5;

    internal static CapsuleFeatureStatus AuthoredEligibility(SupportEquivalenceQueryAnchor question,
        AuthoredSupportScene source, bool mesh)
    {
        V centre = V.From(question.Pose.Position), offset = V.UnitY * R.From(question.Length / 2d);
        var geometry = source.Faces.Select(face => ReadFace(face, centre - offset, centre + offset)).ToArray();
        return Feature(geometry, R.From(question.Radius), R.From(question.Band), mesh,
            CapsuleFeatureResult.Refused(CapsuleFeatureStatus.Unresolved), []).Expected;
    }

    internal static Audit Check(SupportEquivalenceQueryAnchor question, RepresentedSupportScene scene,
        IPhysicsWorld world, IPhysicsQueryLease lease, StaticHandle owner, bool mesh)
    {
        var probe = new CapsuleShape(question.Radius, question.Length);
        if (question.TargetId.HasValue)
        {
            var incident = new CapsuleIncidentFace[256];
            Array.Fill(incident, UntouchedFace);
            var addresses = new int[incident.Length];
            Array.Fill(addresses, -1);
            var result = ((IAuthoredSupportQueries)world).QueryCapsuleFeature(lease, owner, probe,
                question.Pose, question.Band, incident, QueryFilter.StaticsOnly, out int feature, addresses);
            return AuditFeature(question, scene, world, lease, owner, mesh, result, incident, feature, addresses);
        }
        return ReadNeighborhood(question, scene, (IPhysicsSupportNeighborhood)world, lease, out _);
    }

    static Audit ReadNeighborhood(SupportEquivalenceQueryAnchor question, RepresentedSupportScene scene,
        IPhysicsSupportNeighborhood receiver, IPhysicsQueryLease lease, out int published)
    {
        var elements = new SupportElement[SupportNeighborhoodResult.MaximumElements];
        var joins = new ulong[elements.Length * SupportNeighborhoodResult.JoinWordsFor(elements.Length)];
        MarkUnwritten(elements, joins);
        var addresses = new int[elements.Length];
        Array.Fill(addresses, -1);
        var observed = ((IAuthoredSupportQueries)receiver).QuerySupportNeighborhood(lease,
            new(question.Radius, question.Length), question.Pose, question.Band, elements, joins,
            QueryFilter.StaticsOnly, addresses);
        published = observed.Elements;
        return AuditNeighborhood(question, scene, receiver, lease, observed, elements, joins, addresses);
    }

    internal static void MarkUnwritten(SupportElement[] elements, ulong[] joins)
    {
        Array.Fill(elements, UntouchedElement);
        Array.Fill(joins, UntouchedJoin);
    }

    internal static Audit AuditFeature(SupportEquivalenceQueryAnchor question, RepresentedSupportScene scene,
        IPhysicsWorld world, IPhysicsQueryLease lease, StaticHandle owner, bool mesh,
        CapsuleFeatureResult result, CapsuleIncidentFace[] incident, int authoredFeature, int[] authoredFaces)
    {
        if (scene.Fault is { } fault) return new(result.Status, result.Status, fault);
        V centre = V.From(question.Pose.Position), offset = V.UnitY * R.From(question.Length / 2d);
        R radius = R.From(question.Radius), band = R.From(question.Band);
        var geometry = scene.Faces.Select(face => ReadFace(face, centre - offset, centre + offset)).ToArray();
        var slots = result.Status == CapsuleFeatureStatus.Complete ? new RepresentedFeatureSlots(scene.Faces, mesh, scene.SortedEdges) : null;
        var outcome = Feature(geometry, radius, band, mesh, result, incident, authoredFeature, authoredFaces, slots, scene.Addresses);
        if (result.Status == CapsuleFeatureStatus.Complete)
        {
            if (!ReferenceEquals(result.Lease, lease) || !ReferenceEquals(result.QueryWorld, world) ||
                !ReferenceEquals(result.SourceWorld, lease.SourceWorld) || result.Target != owner ||
                result.Origin != lease.Origin || result.GeometryGeneration != lease.GeometryGeneration ||
                result.LeafId != 0 || result.RequiredCapacity != 0 ||
                !incident.AsSpan(result.Written).ToArray().All(row => row == UntouchedFace) ||
                !authoredFaces.Skip(result.Written).All(address => address == -1))
                return outcome with { NumericFailure = "invalid complete closest-feature metadata" };
        }
        else if (result.Written != 0 || result.Lease is not null || result.SourceWorld is not null ||
            result.QueryWorld is not null || result.AxisPoint != default || result.GeometryPoint != default ||
            result.SeparationNormal != default || result.SeparationLower != 0 || result.SeparationUpper != 0 ||
            result.NormalError != 0 || result.PositionErrorMetres != 0 ||
            result.Kind != CapsuleFeatureKind.None || result.Target != default ||
            result.FeatureId != 0 || authoredFeature != -1 || result.LeafId != 0 || result.Origin != default || result.GeometryGeneration != 0 ||
            !incident.All(row => row == UntouchedFace) || !authoredFaces.All(address => address == -1))
            return outcome with { NumericFailure = "refused closest-feature result contains a payload" };
        return outcome;
    }

    internal static Audit AuditNeighborhood(SupportEquivalenceQueryAnchor question, RepresentedSupportScene scene,
        IPhysicsSupportNeighborhood receiver, IPhysicsQueryLease lease, SupportNeighborhoodResult observed,
        SupportElement[] elements, ulong[] joins, int[] authoredAddresses)
    {
        if (scene.Fault is { } fault) return new(observed.Status, observed.Status, fault);
        V centre = V.From(question.Pose.Position), offset = V.UnitY * R.From(question.Length / 2d);
        R radius = R.From(question.Radius), band = R.From(question.Band);
        var faces = scene.Faces.Select(face => ReadFace(face, centre - offset, centre + offset)).ToArray();
        var resultAudit = scene.Tangents.Count > 0 ? Curved(question, scene.Tangents, receiver, lease, observed, elements, joins) :
            Neighborhood(question, scene.Faces, faces, receiver, lease, radius, band, observed, elements, joins);
        if (observed.Status == CapsuleFeatureStatus.Complete)
        {
            var members = elements.AsSpan(0, observed.Elements).ToArray();
            for (int i = 1; i < members.Length; i++)
                if ((members[i - 1].Static.Value, members[i - 1].ElementId).CompareTo((members[i].Static.Value, members[i].ElementId)) >= 0)
                    return resultAudit with { NumericFailure = "members are not ordered by static then element" };
            for (int i = 0; i < members.Length; i++)
                if (!scene.Addresses.Matches(members[i], authoredAddresses[i]))
                    return resultAudit with { NumericFailure = $"invalid authored element {authoredAddresses[i]}" };
            if (!ReferenceEquals(observed.Lease, lease) || !ReferenceEquals(observed.QueryWorld, receiver) ||
                !ReferenceEquals(observed.SourceWorld, lease.SourceWorld) ||
                observed.Origin != lease.Origin || observed.GeometryGeneration != lease.GeometryGeneration ||
                observed.RequiredElements != 0 || observed.JoinWordsPerRow !=
                    SupportNeighborhoodResult.JoinWordsFor(observed.Elements) ||
                !elements.AsSpan(observed.Elements).ToArray().All(row => row == UntouchedElement) ||
                !authoredAddresses.Skip(observed.Elements).All(address => address == -1) ||
                !joins.AsSpan(observed.Elements * observed.JoinWordsPerRow).ToArray().All(word => word == UntouchedJoin))
                return resultAudit with { NumericFailure = "invalid complete neighborhood metadata" };
        }
        else if (observed.Elements != 0 || observed.JoinWordsPerRow != 0 || observed.Lease is not null ||
            observed.QueryWorld is not null || observed.SourceWorld is not null || observed.Origin != default ||
            observed.GeometryGeneration != 0 || observed.Status != CapsuleFeatureStatus.CapacityExceeded && observed.RequiredElements != 0 ||
            !elements.All(row => row == UntouchedElement) || !authoredAddresses.All(address => address == -1) || !joins.All(word => word == UntouchedJoin))
            return resultAudit with { NumericFailure = "refused neighborhood contains a payload" };
        if (observed.Status == CapsuleFeatureStatus.CapacityExceeded &&
            observed.RequiredElements <= Math.Min(elements.Length, SupportNeighborhoodResult.MaximumElements))
            return resultAudit with { NumericFailure = "capacity refusal fits the destination" };
        if (observed.Status == CapsuleFeatureStatus.CapacityExceeded && observed.RequiredElements <= SupportNeighborhoodResult.MaximumElements)
        {
            // A short destination cannot show a member the exact band excludes, so the audited full answer counts them.
            var full = ReadNeighborhood(question, scene, receiver, lease, out int count);
            var failure = resultAudit.NumericFailure ?? full.NumericFailure ??
                (full.Actual == CapsuleFeatureStatus.Complete && count == observed.RequiredElements
                    ? null : "capacity requirement differs from the certified neighborhood");
            return new(CapsuleFeatureStatus.CapacityExceeded, observed.Status, failure);
        }
        return resultAudit;
    }

    static R Min(R a, R b) => a < b ? a : b;

    // A count that fits the maximum is settled by the audited full answer. A larger one has only this set to answer to.
    static bool Miscounts(int published, int required) => published < required ||
        published > SupportNeighborhoodResult.MaximumElements && published != required;

    internal static Audit Curved(SupportEquivalenceQueryAnchor question, IReadOnlyList<OracleTangent> geometry,
        IPhysicsSupportNeighborhood receiver, IPhysicsQueryLease lease, SupportNeighborhoodResult result,
        SupportElement[] elements, ulong[] joins)
    {
        var centre = OracleVector.From(question.Pose.Position);
        var half = new OracleVector(0, question.Length * 0.5, 0);
        var contacts = geometry.ToDictionary(tangent => (tangent.Static, tangent.ElementId),
            tangent => SupportNeighborhoodOracle.TangentContact(tangent, centre - half, centre + half));
        bool Reaches((StaticHandle, int) id, double reach) => contacts[id].Distance - question.Radius <= reach &&
            contacts[id].Height >= -question.Band;
        string? unread = null;
        var beyond = contacts.Keys.Where(id => !Reaches(id, question.Band) && Reaches(id, CertifiedBandReach.Probe(question.Band)))
            .ToDictionary(id => id, id => (Func<SupportElement, bool>)(member => member.Kind == SupportElementKind.Tangent &&
                contacts[id].Distance - question.Radius >= member.SeparationLower &&
                contacts[id].Distance - question.Radius <= member.SeparationUpper));
        var reaching = result.Status is CapsuleFeatureStatus.Complete or CapsuleFeatureStatus.CapacityExceeded
            ? CertifiedBandReach.Read(question, receiver, lease, beyond, out unread) : [];
        var required = contacts.Keys.Where(id => Reaches(id, question.Band) || reaching.Contains(id)).ToArray();
        var expected = required.Length > elements.Length ? CapsuleFeatureStatus.CapacityExceeded : CapsuleFeatureStatus.Complete;
        if (unread is not null) return new(expected, result.Status, unread);
        if (result.Status != CapsuleFeatureStatus.Complete)
            return new(expected, result.Status, result.Status == CapsuleFeatureStatus.CapacityExceeded &&
                Miscounts(result.RequiredElements, required.Length) ? $"expected {required.Length} curved elements" : null);
        var members = elements.AsSpan(0, result.Elements).ToArray();
        var radii = geometry.ToDictionary(tangent => (tangent.Static, tangent.ElementId), tangent => tangent.Radius);
        if (joins.Take(result.Elements * result.JoinWordsPerRow).Any(word => word != 0))
            return new(expected, result.Status, "tangent neighborhood contains a join");
        var ids = members.Select(member => (member.Static, member.ElementId)).ToHashSet();
        if (ids.Count != members.Length) return new(expected, result.Status, "duplicate tangent");
        foreach (var id in required)
            if (!ids.Contains(id))
                return new(expected, result.Status, $"missing required tangent {id}");
        foreach (var element in members)
        {
            if (element.Kind != SupportElementKind.Tangent ||
                !ValidMember(element, question.Band) ||
                !contacts.TryGetValue((element.Static, element.ElementId), out var hit) ||
                !StatedErrorCeilings.Member(element, question.Length, radii[(element.Static, element.ElementId)]) ||
                !(hit.Height >= -question.Band) ||
                !((OracleVector.From(element.Witness) - hit.Witness).Length <= element.PositionErrorMetres) ||
                !((OracleVector.From(element.Normal) - hit.Normal).Length <= element.NormalError) ||
                hit.Distance - question.Radius < element.SeparationLower ||
                hit.Distance - question.Radius > element.SeparationUpper)
                return new(expected, result.Status, $"curved element {element.ElementId} misses its enclosure");
        }
        var contributions = new SupportContribution[256];
        foreach (float slope in new[] { question.Slope, question.AlternateSlope })
        {
            int count = SupportCertification.CertifyNeighborhood(receiver, lease, result, elements, joins,
                question.Axis, slope, contributions);
            if (count != result.Elements) return new(expected, result.Status, "incomplete curved contributions");
            for (int i = 0; i < count; i++)
            {
                if (contributions[i].Kind != Classify(members[i], slope))
                    return new(expected, result.Status, $"curved contribution {members[i].ElementId} has the wrong class");
                if (contributions[i].Kind == CertifiedSupportKind.Refused)
                {
                    if (contributions[i] != default) return new(expected, result.Status, "refused curved contribution contains a payload");
                    continue;
                }
                var member = members[i];
                var hit = contacts[(member.Static, member.ElementId)];
                var n = hit.Normal;
                var w = hit.Witness;
                double height = n.Y > 0 ? w.Y + (n.X * (w.X - question.Axis.X) + n.Z * (w.Z - question.Axis.Y)) / n.Y : double.NaN;
                var published = contributions[i];
                if (!double.IsFinite(height) || Math.Min(height, w.Y) < published.Lower ||
                    Math.Min(height, w.Y) > published.Upper || published.FeatureId != member.ElementId ||
                    (OracleVector.From(published.Normal) - n).Length > member.NormalError ||
                    (OracleVector.From(published.Witness) - w).Length > member.PositionErrorMetres)
                    return new(expected, result.Status, $"curved contribution {member.ElementId} misses its enclosure");
            }
        }
        return new(expected, result.Status, null);
    }

    static Audit Neighborhood(SupportEquivalenceQueryAnchor question, IReadOnlyList<OracleFace> polygons,
        FaceDistance[] faces, IPhysicsSupportNeighborhood receiver, IPhysicsQueryLease lease, R radius, R band,
        SupportNeighborhoodResult observed, SupportElement[] elements, ulong[] joins)
    {
        var polygonMap = polygons.ToDictionary(face => face.ElementId);
        bool Reaches(FaceDistance face, R reach) =>
            face.Matches.Any(pair => Front(pair, face, band) && pair.Distance <= (radius + reach).Square());
        (StaticHandle, int) Key(FaceDistance face) => (polygonMap[face.Identity].Static, face.Identity);
        string? failure = null;
        var beyond = faces.Where(face => !Reaches(face, band) && Reaches(face, R.From(CertifiedBandReach.Probe(question.Band))))
            .ToDictionary(Key, face => (Func<SupportElement, bool>)(member => member.Kind == SupportElementKind.Polygon &&
                face.Matches.Any(pair => Front(pair, face, band) &&
                    WithinSeparation(member.SeparationLower, member.SeparationUpper, pair.Distance, radius))));
        var reaching = observed.Status is CapsuleFeatureStatus.Complete or CapsuleFeatureStatus.CapacityExceeded
            ? CertifiedBandReach.Read(question, receiver, lease, beyond, out failure) : [];
        var required = faces.Where(face => Reaches(face, band) || reaching.Contains(Key(face))).ToArray();
        CapsuleFeatureStatus status = required.Length <= elements.Length
            ? CapsuleFeatureStatus.Complete : CapsuleFeatureStatus.CapacityExceeded;
        if (observed.Status != CapsuleFeatureStatus.Complete)
            return new(status, observed.Status, failure ?? (observed.Status == CapsuleFeatureStatus.CapacityExceeded &&
                Miscounts(observed.RequiredElements, required.Length) ? $"expected {required.Length} polygon members" : null));
        var publishedIds = new HashSet<int>();
        var map = faces.ToDictionary(face => face.Identity);
        foreach (var element in elements.AsSpan(0, observed.Elements))
        {
            if (!publishedIds.Add(element.ElementId) || !polygonMap.TryGetValue(element.ElementId, out var polygon) ||
                element.Static != polygon.Static || !ValidMember(element, question.Band) ||
                !StatedErrorCeilings.Member(element, question.Length, double.PositiveInfinity))
                return new(status, observed.Status, $"invalid polygon member {element.ElementId}");
            if (!map.TryGetValue(element.ElementId, out var face))
            {
                failure ??= $"unknown represented element {element.ElementId}";
                continue;
            }
            if (element.Kind != SupportElementKind.Polygon || !WithinNormal(element.Normal, element.NormalError, face.Normal) ||
                !face.Matches.Any(pair => Front(pair, face, band) &&
                    Within(element.Witness, element.PositionErrorMetres, pair.Geometry) &&
                    WithinSeparation(element.SeparationLower, element.SeparationUpper, pair.Distance, radius)))
                failure ??= $"element {element.ElementId} misses its enclosure";
        }
        foreach (var face in required)
            if (!publishedIds.Contains(face.Identity)) failure ??= $"missing required polygon {face.Identity}";

        var contributions = new SupportContribution[SupportNeighborhoodResult.MaximumElements];
        var sourceNormals = new Dictionary<int, V>();
        foreach (var face in faces) sourceNormals.Add(face.Identity, face.Normal);
        var joined = new bool[observed.Elements, observed.Elements];
        for (int i = 0; i < observed.Elements; i++)
            for (int j = 0; j < observed.JoinWordsPerRow * 64; j++)
            {
                bool expected = i != j && j < observed.Elements &&
                    polygonMap.TryGetValue(elements[i].ElementId, out var a) &&
                    polygonMap.TryGetValue(elements[j].ElementId, out var b) &&
                    SupportFootprintOracle.Joined(a, b, question.Band);
                if (j < observed.Elements) joined[i, j] = expected;
                bool actual = (joins[i * observed.JoinWordsPerRow + j / 64] & (1UL << (j % 64))) != 0;
                if (expected != actual) failure ??= $"polygon join {i}/{j} differs from represented geometry";
            }
        foreach (float slope in new[] { question.Slope, question.AlternateSlope })
        {
            int count = SupportCertification.CertifyNeighborhood(receiver, lease, observed, elements, joins,
                question.Axis, slope, contributions);
            if (count != observed.Elements) failure ??= "incomplete polygon contributions";
            var kinds = elements.Take(observed.Elements).Select(member => Classify(member, slope)).ToArray();
            for (int i = 0; i < count; i++)
            {
                var contribution = contributions[i];
                var expected = kinds[i];
                if (expected == CertifiedSupportKind.Steep && Enumerable.Range(0, observed.Elements)
                    .Any(j => joined[i, j] && kinds[j] == CertifiedSupportKind.Walkable)) expected = CertifiedSupportKind.Refused;
                if (contribution.Kind != expected) failure ??= $"polygon contribution {elements[i].ElementId} has the wrong class";
                if (contribution.Kind == CertifiedSupportKind.Refused)
                {
                    if (contribution != default) failure ??= "refused polygon contribution contains a payload";
                    continue;
                }
                int id = elements[i].ElementId;
                if (!polygonMap.TryGetValue(id, out var face) || !sourceNormals.TryGetValue(id, out var normal) ||
                    normal.Y <= R.Zero)
                {
                    failure ??= $"polygon contribution {id} has no upward represented source";
                    continue;
                }
                var heights = new List<(R Height, int Row)> { (SupportFootprintExactOracle.Plane(face,
                    question.Axis.X, question.Axis.Y).Lower, i) };
                for (int j = 0; j < observed.Elements; j++)
                {
                    if (j == i || !polygonMap.TryGetValue(elements[j].ElementId, out var other)) continue;
                    var n = sourceNormals[other.ElementId];
                    if (n.Y <= R.Zero) continue;
                    if (kinds[j] != contribution.Kind || !joined[i, j]) continue;
                    heights.Add((SupportFootprintExactOracle.Plane(other, question.Axis.X, question.Axis.Y).Lower, j));
                }
                R plane = heights.Select(row => row.Height).Aggregate(Min);
                var witnesses = map[id].Matches;
                if (contribution.FeatureId != id || !witnesses.Any(pair => Within(contribution.Witness, elements[i].PositionErrorMetres, pair.Geometry) &&
                    R.From(contribution.Lower) <= Min(plane, pair.Geometry.Y) &&
                    R.From(contribution.Upper) >= Min(plane, pair.Geometry.Y)) ||
                    !heights.Any(row => row.Height == plane && WithinNormal(contribution.Normal,
                        elements[row.Row].NormalError, sourceNormals[elements[row.Row].ElementId])))
                    failure ??= $"contribution {id} at slope {slope:R} misses its enclosure";
            }
        }
        return new(status, observed.Status, failure);
    }

    static bool ValidMember(SupportElement element, float band)
    {
        static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        return Finite(element.Normal) && Finite(element.Witness) &&
            float.IsFinite(element.NormalError) && element.NormalError >= 0 &&
            float.IsFinite(element.PositionErrorMetres) && element.PositionErrorMetres >= 0 &&
            double.IsFinite(element.SeparationLower) && double.IsFinite(element.SeparationUpper) &&
            element.SeparationLower <= element.SeparationUpper && element.SeparationLower <= band;
    }

    static CertifiedSupportKind Classify(SupportElement element, float slope)
    {
        double lower = element.NormalError == 0 ? element.Normal.Y :
            Math.BitDecrement((double)element.Normal.Y - element.NormalError);
        return lower <= 0 ? CertifiedSupportKind.Refused :
            lower >= slope ? CertifiedSupportKind.Walkable : CertifiedSupportKind.Steep;
    }

    static Audit Feature(FaceDistance[] faces, R radius, R band, bool mesh, CapsuleFeatureResult observed,
        CapsuleIncidentFace[] incident, int authoredFeature = -1, int[]? authoredFaces = null,
        RepresentedFeatureSlots? slots = null, AuthoredSupportAddresses? addresses = null)
    {
        var contacts = faces.SelectMany(face => face.Matches.Where(pair => !mesh || Front(pair, face, R.Zero)))
            .Where(pair => pair.Distance <= (radius + band).Square()).Distinct().ToArray();
        R least = contacts.Length == 0 ? R.Zero : contacts.Select(pair => pair.Distance).Aggregate(Min);
        var first = contacts.Where(pair => pair.Distance == least).ToArray();
        CapsuleFeatureStatus status = contacts.Length == 0 ? CapsuleFeatureStatus.NoFeature :
            first.Length > 1 ? CapsuleFeatureStatus.Ambiguous :
            least == R.Zero || least < (radius - band).Square() ? CapsuleFeatureStatus.Unresolved : CapsuleFeatureStatus.Complete;
        if (observed.Status != CapsuleFeatureStatus.Complete)
        {
            if (observed.RequiredCapacity == 0) return new(status, observed.Status, null);
            int required = status == CapsuleFeatureStatus.Complete
                ? faces.Count(face => face.Contains(first[0].Geometry)) : 0;
            bool valid = observed.Status == CapsuleFeatureStatus.CapacityExceeded && required > incident.Length &&
                observed.RequiredCapacity == required;
            return new(status, observed.Status, valid ? null : "invalid closest-feature capacity requirement");
        }
        if (first.Length == 0) return new(status, observed.Status, "no represented witness in the contact band");
        bool Encloses(Pair hit) => Within(observed.AxisPoint, observed.PositionErrorMetres, hit.Axis) &&
            Within(observed.GeometryPoint, observed.PositionErrorMetres, hit.Geometry) &&
            WithinNormal(observed.SeparationNormal, observed.NormalError, hit.Axis - hit.Geometry) &&
            WithinSeparation(observed.SeparationLower, observed.SeparationUpper, hit.Distance, radius);
        if (!first.Any(Encloses))
            return new(status, observed.Status, "closest witness misses its stated enclosure");
        if (first.Length != 1)
            return new(status, observed.Status, "complete feature has multiple minimizing witnesses");
        if (!StatedErrorCeilings.Feature(observed, incident.AsSpan(0, observed.Written)))
            return new(status, observed.Status, "stated error interval exceeds its publication ceiling");
        var expected = faces.Where(face => face.Contains(first[0].Geometry)).Select(face => face.Identity).Order().ToArray();
        if (expected.Length == 0 || slots!.Identify(first[0].Geometry, expected[0]) != (observed.FeatureId, observed.Kind))
            return new(status, observed.Status, "closest feature address or incidence differs from its represented witness");
        if (!expected.SequenceEqual(incident.Take(observed.Written).Select(face => face.FaceId).Order()))
            return new(status, observed.Status, "incident represented faces differ");
        int[] authored = expected.Select(face => addresses!.Witness(face, first[0].Geometry)).Distinct().ToArray();
        if (authoredFeature != (authored.Length == 1 ? authored[0] : -1))
            return new(status, observed.Status, "authored feature differs from its represented witness");
        string? failure = incident.Take(observed.Written).Select((face, index) => (face, address: authoredFaces![index])).All(row =>
            row.address == addresses!.Face(row.face.FaceId) &&
            row.face.Incidence == observed.Kind && WithinNormal(row.face.Normal, row.face.NormalError,
                faces.Single(candidate => candidate.Identity == row.face.FaceId).Normal))
            ? null : "incident authored face, kind or normal differs from its source";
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
