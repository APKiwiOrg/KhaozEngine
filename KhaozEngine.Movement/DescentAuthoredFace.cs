using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>Authenticated source geometry and support eligibility for a drifted capture.</summary>
internal readonly struct DescentAuthoredFace
{
    readonly PhysicsEvidencePoint[] _points;
    readonly Vector3 _normal;
    internal ReadOnlySpan<PhysicsEvidencePoint> Points => _points;
    internal bool SupportsPath { get; }

    internal DescentAuthoredFace(MovementSurfaceFeature feature, int correspondence)
    {
        _points = correspondence == 0 ? DescentAnalyticIdentity.AuthoredPoints(feature) :
            DescentAnalyticIdentity.CorrespondingPoints(feature, correspondence);
        _normal = feature.Normal;
        SupportsPath = Supports(feature);
    }

    internal static bool Supports(MovementSurfaceFeature feature) =>
        feature.IsValid && feature.Normal.Y > 0 && DescentGeometry.Cross(
            new(feature.A.X, feature.A.Z), new(feature.B.X, feature.B.Z), new(feature.C.X, feature.C.Z)).Sign != 0;

    internal bool Matches(MovementSurfaceFeature feature) =>
        _normal == feature.Normal && DescentAnalyticIdentity.MatchesExactly(Points, feature);
}
