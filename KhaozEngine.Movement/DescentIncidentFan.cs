using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>Certifies one non-overlapping incident surface before the analytic field selects its member.</summary>
internal static class DescentIncidentFan
{
    internal static int SelectAuthored(DescentFace[] faces, List<int> incident, IMovementAnalyticSupportSource source,
        Vector2 axis, ReadOnlySpan<int> candidates, PhysicsEvidencePoint[]?[] authored, List<int> authoredIncident)
    {
        Validate(faces, incident, source, axis, null);
        if (source.Describe(axis, out var named) != MovementAvailability.Known || !named.IsValid) throw Refuse();
        var namedPoints = DescentAnalyticIdentity.AuthoredPoints(named);
        if (!DescentGeometry.Contains(namedPoints, axis.X, axis.Y)) throw Refuse();
        var at = new DescentPoint(axis.X, axis.Y);
        var height = DescentGeometry.Height(namedPoints, at);
        authoredIncident.Clear();
        foreach (int index in candidates)
        {
            if (!faces[index].Analytic || faces[index].Normal.Y <= 0) continue;
            var points = Points(faces, authored, index);
            if (DescentGeometry.Contains(points, axis.X, axis.Y) && DescentGeometry.Height(points, at).Equals(height))
                authoredIncident.Add(index);
        }
        Validate(faces, authoredIncident, source, axis, authored);
        int canonical = FindCanonical(faces, authoredIncident, named);
        foreach (int witness in incident)
        {
            var face = faces[witness];
            if (face.CanonicalOwner != named.Owner) continue;
            if (authoredIncident.Contains(witness)) return canonical;
            foreach (int target in authoredIncident)
                if (source.AreAdjacent(face.Key, faces[target].Key) && SharedEdge(
                    Points(faces, authored, witness), Points(faces, authored, target), axis, face.AuthoredDriftMetres))
                    return canonical;
        }
        throw Refuse();
    }

    internal static int Select(DescentFace[] faces, List<int> incident, IMovementAnalyticSupportSource source, Vector2 axis)
    {
        if (incident.Count == 0) throw Refuse();
        if (incident.Count == 1 && !faces[incident[0]].Analytic) return incident[0];
        Validate(faces, incident, source, axis, null);
        if (source.Describe(axis, out var named) != MovementAvailability.Known) throw Refuse();
        return FindCanonical(faces, incident, named);
    }

    private static int FindCanonical(DescentFace[] faces, List<int> incident, MovementSurfaceFeature named)
    {
        foreach (int f in incident)
        {
            var face = faces[f];
            if (face.Key != named.Key || face.CanonicalOwner != named.Owner) continue;
            if (!DescentAnalyticIdentity.Matches(face.Points, named, face.AuthoredDriftMetres))
                throw new PhysicsNavDescentEvidenceException(PhysicsNavDescentEvidenceReason.IdentityUnavailable,
                    PhysicsEvidenceStatus.Unavailable);
            return f;
        }
        throw Refuse();
    }

    private static void Validate(DescentFace[] faces, List<int> incident, IMovementAnalyticSupportSource source,
        Vector2 axis, PhysicsEvidencePoint[]?[]? authored)
    {
        if (incident.Count == 0) throw Refuse();
        foreach (int f in incident)
            if (!faces[f].Analytic || faces[f].CanonicalOwner != faces[incident[0]].CanonicalOwner) throw Refuse();

        // Every pair matters. Two later members can overlap without overlapping the first triangle.
        for (int i = 0; i < incident.Count; i++)
            for (int j = i + 1; j < incident.Count; j++)
            {
                var a = faces[incident[i]]; var b = faces[incident[j]];
                if (a.Key == b.Key || DescentGeometry.Area2(DescentGeometry.Overlap(
                    DescentGeometry.Project(Points(faces, authored, incident[i])),
                    DescentGeometry.Project(Points(faces, authored, incident[j])))).Sign > 0) throw Refuse();
            }

        var reached = new bool[incident.Count];
        reached[0] = true;
        int count = 1;
        bool changed;
        do
        {
            changed = false;
            for (int i = 0; i < incident.Count; i++)
            {
                if (!reached[i]) continue;
                for (int j = 0; j < incident.Count; j++)
                {
                    if (reached[j]) continue;
                    var a = faces[incident[i]]; var b = faces[incident[j]];
                    if (!source.AreAdjacent(a.Key, b.Key) || !SharedEdge(
                        Points(faces, authored, incident[i]), Points(faces, authored, incident[j]), axis)) continue;
                    reached[j] = true; count++; changed = true;
                }
            }
        } while (changed && count < incident.Count);
        if (count != incident.Count) throw Refuse();
    }

    private static ReadOnlySpan<PhysicsEvidencePoint> Points(
        DescentFace[] faces, PhysicsEvidencePoint[]?[]? authored, int index) =>
        authored?[index] is { } points ? points : faces[index].Points;

    static bool SharedEdge(ReadOnlySpan<PhysicsEvidencePoint> a, ReadOnlySpan<PhysicsEvidencePoint> b, Vector2 axis, float drift = 0)
    {
        for (int i = 0; i < a.Length; i++)
            for (int j = 0; j < b.Length; j++)
                if (SharedSegment(a[i], a[(i + 1) % a.Length], b[j], b[(j + 1) % b.Length], axis, drift)) return true;
        return false;
    }

    static bool SharedSegment(PhysicsEvidencePoint a, PhysicsEvidencePoint b, PhysicsEvidencePoint c, PhysicsEvidencePoint d,
        Vector2 axis, float drift)
    {
        var x = new DescentNumber(b.X) - new DescentNumber(a.X);
        var z = new DescentNumber(b.Z) - new DescentNumber(a.Z);
        var y = new DescentNumber(b.Y) - new DescentNumber(a.Y);
        if (x.Sign == 0 && z.Sign == 0) return false;
        bool OnLine(PhysicsEvidencePoint p)
        {
            var px = new DescentNumber(p.X) - new DescentNumber(a.X);
            var pz = new DescentNumber(p.Z) - new DescentNumber(a.Z);
            var py = new DescentNumber(p.Y) - new DescentNumber(a.Y);
            return (x * pz - z * px).Sign == 0 &&
                (x.Sign != 0 ? x * py - y * px : z * py - y * pz).Sign == 0;
        }
        if (!OnLine(c) || !OnLine(d)) return false;
        var av = new DescentNumber(x.Sign != 0 ? a.X : a.Z); var bv = new DescentNumber(x.Sign != 0 ? b.X : b.Z);
        var cv = new DescentNumber(x.Sign != 0 ? c.X : c.Z); var dv = new DescentNumber(x.Sign != 0 ? d.X : d.Z);
        var start = Max(Min(av, bv), Min(cv, dv)); var end = Min(Max(av, bv), Max(cv, dv));
        var at = new DescentNumber(x.Sign != 0 ? axis.X : axis.Y);
        if (start >= end) return false;
        var px = new DescentNumber(axis.X) - new DescentNumber(a.X);
        var pz = new DescentNumber(axis.Y) - new DescentNumber(a.Z);
        if (drift == 0) return (x * pz - z * px).Sign == 0 && start <= at && at <= end;
        var t0 = (start - av) / (bv - av);
        var t1 = (end - av) / (bv - av);
        var closest = Max(Min(t0, t1), Min(Max(t0, t1), (px * x + pz * z) / (x * x + z * z)));
        var dx = px - x * closest;
        var dz = pz - z * closest;
        var max = new DescentNumber(drift);
        return dx * dx + dz * dz <= max * max;
    }
    static DescentNumber Min(DescentNumber a, DescentNumber b) => a < b ? a : b;
    static DescentNumber Max(DescentNumber a, DescentNumber b) => a > b ? a : b;
    static PhysicsNavDescentEvidenceException Refuse() => new(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous, PhysicsEvidenceStatus.Unavailable);
}

internal static class DescentAnalyticIdentity
{
    internal static bool TryAuthenticate(IMovementAnalyticSupportSource source, MovementSupportKey installedOwner,
        int address, PhysicsEvidencePoint[] points, float drift, out MovementSurfaceFeature feature)
    {
        feature = default;
        if (points.Length != 3) return false;
        if (drift == 0)
        {
            var centre = new Vector2((float)points.Average(p => p.X), (float)points.Average(p => p.Z));
            return source.Describe(centre, out feature) == MovementAvailability.Known && MatchesExactly(points, feature);
        }
        if (source is not IMovementAnalyticCaptureSource inventory) return false;
        MovementSurfaceFeature match = default;
        bool found = false, valid = true;
        var status = inventory.VisitCaptureCandidates(installedOwner, address, Visit);
        if (status != MovementAvailability.Known || !valid || !found) return false;
        feature = match;
        return true;

        bool Visit(MovementSurfaceFeatureKey key)
        {
            if (source.GetFeature(key, out var next) != MovementAvailability.Known || !next.IsValid || next.Key != key)
            {
                valid = false;
                return false;
            }
            int matchings = MatchCount(points, next, drift);
            if (matchings == 0) return true;
            if (matchings > 1 || found && next.Key != match.Key)
            {
                valid = false;
                return false;
            }
            match = next;
            found = true;
            return true;
        }
    }

    internal static PhysicsEvidencePoint[] AuthoredPoints(MovementSurfaceFeature feature) =>
        [Point(feature.A), Point(feature.B), Point(feature.C)];

    private static PhysicsEvidencePoint Point(Vector3 point) => new(point.X, point.Y, point.Z);

    internal static bool Matches(ReadOnlySpan<PhysicsEvidencePoint> points, MovementSurfaceFeature authored, float drift) =>
        drift == 0 ? MatchesExactly(points, authored) : MatchCount(points, authored, drift) == 1;

    private static bool MatchesExactly(ReadOnlySpan<PhysicsEvidencePoint> points, MovementSurfaceFeature authored)
    {
        if (points.Length != 3) return false;
        foreach (var point in points)
            if (!SamePoint(point, authored.A) && !SamePoint(point, authored.B) && !SamePoint(point, authored.C))
                return false;
        return true;
    }

    private static bool SamePoint(PhysicsEvidencePoint point, Vector3 authored) =>
        point.X == authored.X && point.Y == authored.Y && point.Z == authored.Z;

    private static int MatchCount(ReadOnlySpan<PhysicsEvidencePoint> points, MovementSurfaceFeature authored, float drift)
    {
        if (points.Length != 3 || !float.IsFinite(drift) || drift < 0) return 0;
        var bound = drift == 0 ? default : new DescentNumber(drift);
        var squared = drift == 0 ? default : bound * bound;
        int first = Candidates(points[0], authored, squared);
        int second = Candidates(points[1], authored, squared);
        int third = Candidates(points[2], authored, squared);
        return Match(1, 2, 4) + Match(1, 4, 2) + Match(2, 1, 4) +
            Match(2, 4, 1) + Match(4, 1, 2) + Match(4, 2, 1);

        int Match(int a, int b, int c) => (first & a) != 0 && (second & b) != 0 && (third & c) != 0 ? 1 : 0;
    }

    private static int Candidates(PhysicsEvidencePoint point, MovementSurfaceFeature authored, DescentNumber squared) =>
        (Within(point, authored.A, squared) ? 1 : 0) |
        (Within(point, authored.B, squared) ? 2 : 0) |
        (Within(point, authored.C, squared) ? 4 : 0);

    private static bool Within(PhysicsEvidencePoint point, Vector3 authored, DescentNumber squared)
    {
        if (squared.Sign == 0) return point.X == authored.X && point.Y == authored.Y && point.Z == authored.Z;
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z) ||
            !float.IsFinite(authored.X) || !float.IsFinite(authored.Y) || !float.IsFinite(authored.Z)) return false;
        var x = new DescentNumber(point.X) - new DescentNumber(authored.X);
        var y = new DescentNumber(point.Y) - new DescentNumber(authored.Y);
        var z = new DescentNumber(point.Z) - new DescentNumber(authored.Z);
        return x * x + y * y + z * z <= squared;
    }
}
