using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

/// <summary>One authored collision box placed in the world, in absolute document metres: the box tile world physics
/// builds and the tile editor draws and reports. Checked before it is handed out: every value is a finite float, every
/// half extent is above 0, <see cref="Bottom"/> is below <see cref="Top"/>, <see cref="Orientation"/> is a unit
/// quaternion, and the bounds physics declares for the box (<see cref="TileColliderBounds"/>) are finite. The
/// orientation is the identity for a box whose whole turn is a quarter turn, with the half extents already along the
/// world axes, and a yaw about +Y otherwise, with <see cref="YawDegrees"/> the turn clockwise seen from above.</summary>
internal readonly record struct TilePlacedCollisionBox(Vector3 Centre, Vector3 HalfExtents, float Bottom, float Top,
    Quaternion Orientation, float YawDegrees)
{
    internal float CentreX => Centre.X;

    internal float CentreZ => Centre.Z;

    internal float HalfX => HalfExtents.X;

    internal float HalfZ => HalfExtents.Z;
}

/// <summary>The loaded regions' bounding corner range, which a box's ground search is clamped to: past it the ground
/// carries on level, as the floor sampler has it. Taken once per pass over a document, so placing many boxes does not
/// walk the region table for each.</summary>
internal readonly struct TileLoadedCorners
{
    readonly int _minX, _maxX, _minZ, _maxZ;

    TileLoadedCorners(int minX, int maxX, int minZ, int maxZ) =>
        (_minX, _maxX, _minZ, _maxZ) = (minX, maxX, minZ, maxZ);

    /// <summary>The corners of every loaded region, from the first region's south-west corner to the last one's far
    /// edge inclusive: the rectangle the floor sampler bounds, taken from the region indices in wide arithmetic and
    /// clamped to the int corner domain, so the far edge of the domain's last region column or row, past
    /// <see cref="int.MaxValue"/>, stops at the domain's last corner. A document with no region answers the single
    /// corner at the origin.</summary>
    internal static TileLoadedCorners Of(TileWorldDocument document)
    {
        long minX = long.MaxValue, maxX = long.MinValue, minZ = long.MaxValue, maxZ = long.MinValue;
        foreach (RegionCoord region in document.Regions.Keys)
        {
            minX = Math.Min(minX, region.Rx);
            maxX = Math.Max(maxX, region.Rx);
            minZ = Math.Min(minZ, region.Rz);
            maxZ = Math.Max(maxZ, region.Rz);
        }
        return minX > maxX
            ? new TileLoadedCorners(0, 0, 0, 0)
            : new TileLoadedCorners(Corner(minX * TileRegion.Size), Corner((maxX + 1) * TileRegion.Size),
                Corner(minZ * TileRegion.Size), Corner((maxZ + 1) * TileRegion.Size));
    }

    static int Corner(long corner) => (int)Math.Clamp(corner, int.MinValue, int.MaxValue);

    internal khaoz_tiles_corner_range NativeBounds() =>
        new() { x0 = _minX, x1 = _maxX, z0 = _minZ, z1 = _maxZ };
}

/// <summary>
/// Where an archetype's authored collision boxes (<see cref="TileObjectArchetype.CollisionBoxes"/>) stand once an
/// object is placed. The ONE placement rule tile world physics builds its object colliders from and the tile editor
/// draws and reports, so the two never disagree about where a seat is.
/// <para>Planar: the box's local centre goes through the object's anchor and planar basis exactly as a walk surface
/// rect does (<see cref="TileObjectPlacement.AnchorPlanar"/> and <see cref="TileObjectPlacement.PlanarBasis(TileObjectArchetype, int, out float, out float)"/>),
/// and the box's own axes turn by the whole turn: the instance rotation, the archetype's yaw offset and the box's
/// own yaw. Each of the two turns that is a whole number of quarter turns answers exact axes with no trigonometry,
/// and a whole turn that is one makes the box axis-aligned.</para>
/// <para>Vertical: the top is the standing height (the document height at the anchor) plus the box's
/// <see cref="TileCollisionBox.MaxY"/>, and the bottom is the standing height plus its
/// <see cref="TileCollisionBox.MinY"/>. A box resting on or sunk below the base (MinY at or below 0) reaches further
/// down to the lowest ground lattice corner under its plan bounds when that is lower, the rule the footprint box keeps,
/// so on a slope it meets the ground on its downhill side instead of leaving a gap a foot can catch under. Every corner
/// is read as the document reads it, a missing region's corner taking the edge-extended or base height, within the
/// loaded regions' bounding corners, and the search touches only the loaded regions under the box. A box raised off
/// the base keeps its authored bottom, so the space under a table top or an awning stays open.</para>
/// <para>Every sum is taken in double and only the final values become floats, each checked, so a box whose finite
/// bounds would overflow a float sum still places at its midpoint, and one that a float cannot hold places nothing:
/// a value or a turn past the float range, a height that rounds away at its standing height, or turned corners past
/// the float range, which physics could not declare bounds for.</para>
/// </summary>
internal static class TileCollisionBoxes
{
    /// <summary>Whether physics describes a placed object of this archetype by its boxes: a non-roof <c>Solid</c> or
    /// <c>Diagonal</c> archetype that lists any. The loader refuses boxes on the other kinds, and this still holds the
    /// line for a kind edited after load.</summary>
    internal static bool Describes(TileObjectArchetype archetype) =>
        archetype is { IsRoof: false, CollisionBoxes.Count: > 0 }
        && archetype.CollisionKind is TileCollisionKind.Solid or TileCollisionKind.Diagonal;

    /// <summary>Places one box of a placed object's archetype. False for a null box, or one edited after load into a
    /// non-finite or empty one, and for one whose placed centre, extents, turn or turned corners leave the float range
    /// or whose thickness does not survive being added to its standing height, as the bottom and top floats the editor
    /// reports. Each places nothing, the way a walk surface rect
    /// that resolves empty covers nothing.</summary>
    internal static bool TryPlace(TileWorldDocument document, TileLoadedCorners corners, TileObjectArchetype archetype,
        TileObject o, TileCollisionBox? box, out TilePlacedCollisionBox placed)
    {
        placed = default;
        if (box is null) return false;
        var request = new khaoz_tiles_box_request
        {
            anchor_tile = new() { x = o.X, z = o.Z, plane = o.Plane },
            rotation = o.Rotation,
            size_x = archetype.SizeX,
            size_z = archetype.SizeZ,
            yaw_offset_degrees = archetype.YawOffsetDegrees,
            box = new()
            {
                min_x = box.MinX, max_x = box.MaxX, min_y = box.MinY, max_y = box.MaxY,
                min_z = box.MinZ, max_z = box.MaxZ, yaw_degrees = box.YawDegrees,
            },
        };
        return TileLiveHeightQueries.PlaceBox(document, corners.NativeBounds(), request, out placed);
    }

    /// <summary>The lowest lattice corner of an inclusive range, as <see cref="TileWorldDocument.CornerHeightCm"/> reads
    /// each, and how many corners the loaded regions supplied. An empty range answers <see cref="short.MaxValue"/>.</summary>
    internal static short LowestCornerCm(TileWorldDocument document, int plane, int x0, int x1, int z0, int z1,
        out long cornersRead) =>
        TileLiveHeightQueries.LowestCorner(document, new() { plane = plane, x0 = x0, x1 = x1, z0 = z0, z1 = z1 },
            out cornersRead);
}
