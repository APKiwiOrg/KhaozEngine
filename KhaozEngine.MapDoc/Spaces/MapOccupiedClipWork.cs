using KhaozEngine.Diagnostics;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>Bounds the half-plane work of long occupied-polygon cuts.</summary>
internal sealed class MapOccupiedClipWork(long limit = MapOccupiedClipWork.Limit)
{
    const int SmallPolygonCorners = 8;
    internal const long Limit = 262_144;
    internal const string Budget = "MaxOccupiedClipWork";
    internal long Charged { get; private set; }

    internal MapOccupiedClipWork? For(int vertices, int edges) =>
        vertices > SmallPolygonCorners || edges > SmallPolygonCorners ? this : null;

    internal void Charge(int vertices)
    {
        long steps = vertices + 1L;
        long next = checked(Charged + steps);
        if (CapacityDemandDiagnostics.Check(this, "MapOccupiedClipWork.Charge", Budget, Charged, steps, limit,
            next > limit, CapacityDemandLifetime.Cumulative))
            throw MapMembershipWorkLimit.Refusal(Budget, next, limit);
        Charged = next;
    }
}
