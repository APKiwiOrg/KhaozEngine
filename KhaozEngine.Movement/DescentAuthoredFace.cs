using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>The authenticated authored feature of one installed analytic triangle, with its vertices in represented order.</summary>
internal readonly struct DescentAuthoredFace
{
    readonly PhysicsEvidencePoint[] _points;
    readonly Vector3 _normal;
    internal MovementSurfaceFeatureKey Key { get; }
    internal MovementSupportKey Owner { get; }
    internal ReadOnlySpan<PhysicsEvidencePoint> Points => _points;
    internal bool SupportsPath { get; }

    internal DescentAuthoredFace(MovementSurfaceFeature feature, int correspondence)
    {
        _points = DescentAnalyticIdentity.CorrespondingPoints(feature, correspondence);
        _normal = feature.Normal;
        Key = feature.Key;
        Owner = feature.Owner;
        SupportsPath = Supports(feature);
    }

    internal static bool Supports(MovementSurfaceFeature feature) =>
        feature.IsValid && feature.Normal.Y > 0 && DescentGeometry.Cross(
            new(feature.A.X, feature.A.Z), new(feature.B.X, feature.B.Z), new(feature.C.X, feature.C.Z)).Sign != 0;

    internal bool Matches(MovementSurfaceFeature feature) =>
        _normal == feature.Normal && DescentAnalyticIdentity.MatchesExactly(Points, feature);

    internal bool IsSameFeature(DescentAuthoredFace other, int rotation) =>
        Key == other.Key && Owner == other.Owner && _normal == other._normal &&
        DescentGeometry.SameFromVertex(_points, other._points, rotation);
}
