using System.Numerics;

namespace KhaozEngine.TileWorld.Physics;

internal readonly record struct TileColliderProvenance(string OwnerLocalId,
    Vector3 AbsoluteMinimum, Vector3 AbsoluteMaximum)
{
    internal RegionCoord? GroundRegion { get; init; }
}
