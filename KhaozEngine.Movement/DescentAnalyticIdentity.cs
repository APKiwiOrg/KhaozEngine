using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>Resolves the authored feature behind one installed analytic triangle.</summary>
internal static class DescentAnalyticIdentity
{
    /// <summary>The rule for a capture with no drift: the field selects at the float centroid and every vertex is an exact member.</summary>
    internal static bool TryDescribeExact(IMovementAnalyticSupportSource source, PhysicsEvidencePoint[] points,
        out MovementSurfaceFeature feature)
    {
        feature = default;
        if (points.Length != 3) return false;
        var centre = new Vector2((float)points.Average(p => p.X), (float)points.Average(p => p.Z));
        return source.Describe(centre, out feature) == MovementAvailability.Known && MatchesExactly(points, feature);
    }

    /// <summary>The rule for a mixed capture: one valid inventory key for the installed address, matched by one vertex correspondence within the audit.</summary>
    internal static bool TryResolve(IMovementAnalyticSupportSource source, MovementSupportKey installedOwner, int address,
        PhysicsEvidencePoint[] points, float audit, out DescentAuthoredFace authored, DescentCaptureIndexBudget? retained = null)
    {
        authored = default;
        if (points.Length != 3 || !float.IsFinite(audit) || audit < 0 ||
            source is not IMovementAnalyticCaptureSource inventory) return false;
        var bound = new DescentNumber(audit);
        var squared = bound * bound;
        MovementSurfaceFeature match = default;
        int correspondence = 0;
        bool valid = true;
        var status = inventory.VisitCaptureCandidates(installedOwner, address, Visit);
        if (status != MovementAvailability.Known || !valid || correspondence == 0) return false;
        retained?.Reserve(3, 24);
        authored = new(match, correspondence);
        return true;

        bool Visit(MovementSurfaceFeatureKey key)
        {
            if (source.GetFeature(key, out var next) != MovementAvailability.Known || !next.IsValid || next.Key != key)
            {
                valid = false;
                return false;
            }
            int matchings = MatchingPermutations(points, next, squared);
            if (matchings == 0) return true;
            if (!BitOperations.IsPow2(matchings) || correspondence != 0 && next.Key != match.Key)
            {
                valid = false;
                return false;
            }
            match = next;
            correspondence = matchings;
            return true;
        }
    }

    /// <summary>Accepts a field selection only when it equals the inventory's feature under the same key.</summary>
    internal static bool TryConfirm(IMovementAnalyticSupportSource source, MovementSurfaceFeature selection,
        out MovementSurfaceFeature feature) =>
        source.GetFeature(selection.Key, out feature) == MovementAvailability.Known && feature.IsValid &&
        feature.Key == selection.Key && feature.Owner == selection.Owner && feature.Normal == selection.Normal &&
        SameVertices(AuthoredPoints(selection), feature);

    internal static PhysicsEvidencePoint[] AuthoredPoints(MovementSurfaceFeature feature) =>
        [Point(feature.A), Point(feature.B), Point(feature.C)];

    internal static PhysicsEvidencePoint[] CorrespondingPoints(MovementSurfaceFeature feature, int correspondence)
    {
        var a = Point(feature.A);
        var b = Point(feature.B);
        var c = Point(feature.C);
        return correspondence switch
        {
            1 => [a, b, c],
            2 => [a, c, b],
            4 => [b, a, c],
            8 => [b, c, a],
            16 => [c, a, b],
            32 => [c, b, a],
            _ => throw new ArgumentOutOfRangeException(nameof(correspondence)),
        };
    }

    private static PhysicsEvidencePoint Point(Vector3 point) => new(point.X, point.Y, point.Z);

    internal static bool MatchesExactly(ReadOnlySpan<PhysicsEvidencePoint> points, MovementSurfaceFeature authored)
    {
        if (points.Length != 3) return false;
        foreach (var point in points)
            if (!SamePoint(point, authored.A) && !SamePoint(point, authored.B) && !SamePoint(point, authored.C))
                return false;
        return true;
    }

    internal static bool SameVertices(ReadOnlySpan<PhysicsEvidencePoint> points, MovementSurfaceFeature authored)
    {
        if (!MatchesExactly(points, authored)) return false;
        bool a = false, b = false, c = false;
        foreach (var point in points)
        {
            a |= SamePoint(point, authored.A);
            b |= SamePoint(point, authored.B);
            c |= SamePoint(point, authored.C);
        }
        return a && b && c;
    }

    /// <summary>Whether each authored vertex is a float triple within the audit of its represented vertex.</summary>
    internal static bool WithinAudit(ReadOnlySpan<PhysicsEvidencePoint> represented, ReadOnlySpan<PhysicsEvidencePoint> authored, float audit)
    {
        if (authored.Length == 0) return true;
        if (represented.Length != authored.Length) return false;
        var bound = new DescentNumber(audit);
        var squared = bound * bound;
        for (int i = 0; i < authored.Length; i++)
        {
            var a = authored[i];
            if (!TerrainEvidenceBinary.SingleExact(a.X) || !TerrainEvidenceBinary.SingleExact(a.Y) || !TerrainEvidenceBinary.SingleExact(a.Z) ||
                !Within(represented[i], new((float)a.X, (float)a.Y, (float)a.Z), squared)) return false;
        }
        return true;
    }

    private static bool SamePoint(PhysicsEvidencePoint point, Vector3 authored) =>
        point.X == authored.X && point.Y == authored.Y && point.Z == authored.Z;

    private static int MatchingPermutations(ReadOnlySpan<PhysicsEvidencePoint> points, MovementSurfaceFeature authored,
        DescentNumber squared)
    {
        int first = Candidates(points[0], authored, squared);
        int second = Candidates(points[1], authored, squared);
        int third = Candidates(points[2], authored, squared);
        return Match(1, 2, 4) | Match(1, 4, 2) << 1 | Match(2, 1, 4) << 2 |
            Match(2, 4, 1) << 3 | Match(4, 1, 2) << 4 | Match(4, 2, 1) << 5;

        int Match(int a, int b, int c) => (first & a) != 0 && (second & b) != 0 && (third & c) != 0 ? 1 : 0;
    }

    private static int Candidates(PhysicsEvidencePoint point, MovementSurfaceFeature authored, DescentNumber squared) =>
        (Within(point, authored.A, squared) ? 1 : 0) |
        (Within(point, authored.B, squared) ? 2 : 0) |
        (Within(point, authored.C, squared) ? 4 : 0);

    private static bool Within(PhysicsEvidencePoint point, Vector3 authored, DescentNumber squared)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z) ||
            !float.IsFinite(authored.X) || !float.IsFinite(authored.Y) || !float.IsFinite(authored.Z)) return false;
        var x = new DescentNumber(point.X) - new DescentNumber(authored.X);
        var y = new DescentNumber(point.Y) - new DescentNumber(authored.Y);
        var z = new DescentNumber(point.Z) - new DescentNumber(authored.Z);
        return x * x + y * y + z * z <= squared;
    }
}
