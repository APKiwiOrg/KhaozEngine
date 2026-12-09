using System;
using System.Numerics;
using KhaozEngine.Locomotion;

namespace KhaozEngine.Tests.TileWorld.Physics.Fixtures;

/// <summary>A generic source whose keys survive an edit elsewhere, unlike the tile source's lattice fingerprint.</summary>
internal sealed class ContactTerrainStableKeySource(IMovementAnalyticSupportSource inner)
    : IMovementAnalyticSupportSource, IMovementAnalyticSupportCandidates, IMovementAnalyticCaptureSource
{
    const string Stable = "world/stable-ground";
    readonly string _source = inner.Describe(new(0.5f, -0.5f), out var probe) == MovementAvailability.Known
        ? probe.Key.Source : throw new InvalidOperationException("The probe axis has no authored face.");

    public bool Matches(Func<float, float, float> height, Func<float, float, Vector3>? normal, OrdinaryGroundSpace space) =>
        inner.Matches(height, normal, space);

    public MovementAvailability Describe(Vector2 absoluteAxis, out MovementSurfaceFeature feature)
    {
        var status = inner.Describe(absoluteAxis, out feature);
        if (status == MovementAvailability.Known) feature = Outward(feature);
        return status;
    }

    public MovementAvailability GetFeature(MovementSurfaceFeatureKey key, out MovementSurfaceFeature feature)
    {
        var status = inner.GetFeature(Inward(key), out feature);
        if (status == MovementAvailability.Known) feature = Outward(feature);
        return status;
    }

    public bool AreAdjacent(MovementSurfaceFeatureKey first, MovementSurfaceFeatureKey second) =>
        inner.AreAdjacent(Inward(first), Inward(second));

    public MovementAvailability VisitAdjacentCandidates(MovementSurfaceFeatureKey key, MovementAnalyticSupportCandidateVisitor visitor) =>
        ((IMovementAnalyticSupportCandidates)inner).VisitAdjacentCandidates(Inward(key), next => visitor(Outward(next)));

    public MovementAvailability VisitCaptureCandidates(MovementSupportKey installedOwner, int feature,
        MovementAnalyticSupportCandidateVisitor visitor) =>
        ((IMovementAnalyticCaptureSource)inner).VisitCaptureCandidates(installedOwner, feature, next => visitor(Outward(next)));

    static MovementSurfaceFeature Outward(MovementSurfaceFeature feature) => feature with { Key = Outward(feature.Key) };

    static MovementSurfaceFeatureKey Outward(MovementSurfaceFeatureKey key) => key with { Source = Stable };

    MovementSurfaceFeatureKey Inward(MovementSurfaceFeatureKey key) =>
        key.Source == Stable ? key with { Source = _source } : key;
}
