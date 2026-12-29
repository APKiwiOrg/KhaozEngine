using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>Reuses a canonical flat floor polygon where a rectangular room covers the whole piece.</summary>
internal sealed class MapOccupiedFloorShare(MapRecordRef authoredParent, MapOccupiedBoundary low, MapOccupiedBoundary high,
    MapExactValue lower, MapExactValue upper)
{
    [ThreadStatic] static long t_sharedPieces;
    internal static long ThreadSharedPieces => t_sharedPieces;

    (MapOccupiedBoundary Lower, MapOccupiedBoundary Upper, bool UsesFloor) _previous;
    (string Id, IReadOnlyList<string> Path)? _identity;

    internal static bool IsRectangle(IReadOnlyList<MapWideXz> polygon, MapWaterPolygons.Bounds bounds)
    {
        if (polygon.Count != 4) return false;
        foreach (var point in polygon)
            if ((!point.X.Equals(bounds.Min.X) && !point.X.Equals(bounds.Max.X)) ||
                (!point.Z.Equals(bounds.Min.Z) && !point.Z.Equals(bounds.Max.Z))) return false;
        return true;
    }

    internal static bool CoversFlatFloor(MapWaterPolygons.Bounds room, MapWaterPolygons.Bounds extent,
        MapOccupiedPiece parent, out MapExactValue height)
    {
        height = default;
        if (parent.Path.Count != 0 || parent.UpperFaces is not null || parent.UpperPlane is not null ||
            parent.LowerPlane is not null || parent.LowerFaces.Count != 1 ||
            !room.Contains(extent.Min) || !room.Contains(extent.Max))
            return false;
        var triangle = parent.LowerFaces[0].Triangle;
        height = triangle.A.Y;
        return height == triangle.B.Y && height == triangle.C.Y;
    }

    internal MapOccupiedPiece Reuse(string space, MapOccupiedPiece floor, MapExactValue height)
    {
        t_sharedPieces++;
        bool usesFloor = height.CompareTo(lower) >= 0;
        var lowerBoundary = usesFloor ? floor.LowerBoundary : low;
        var key = (floor.LowerBoundary, floor.UpperBoundary, usesFloor);
        if (_identity is null || _previous != key)
        {
            IReadOnlyList<string> path = Array.AsReadOnly(new[]
                { authoredParent.Id, floor.LowerBoundary.OwnerId, floor.LowerBoundary.Role, floor.UpperBoundary.OwnerId, floor.UpperBoundary.Role });
            _identity = (MapOccupiedPartitions.Fragment(space, lowerBoundary, high, path).Id, path);
            _previous = key;
        }
        var identity = _identity.Value;
        return new(space, identity.Id, lowerBoundary, high, floor.Polygon,
            usesFloor ? floor.LowerFaces : [], null, usesFloor ? floor.LowerPlane : lower, upper)
        {
            Path = identity.Path,
            AuthoredParent = authoredParent
        };
    }
}
