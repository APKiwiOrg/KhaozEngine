using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.MapDoc.Spaces;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Tells without encoding them that two patches encode to the same bytes. A false answer only costs an encoding. Only the second one can be invalid.</summary>
internal static class MapPatchContent
{
    internal static bool Same(MapSurfacePatch a, MapSurfacePatch b) =>
        a.Key == b.Key && (a.CellMinX, a.CellMinZ, a.Width, a.Depth) == (b.CellMinX, b.CellMinZ, b.Width, b.Depth) &&
        a.Heights.AsSpan().SequenceEqual(b.Heights) && a.Presence.AsSpan().SequenceEqual(b.Presence) &&
        MemoryMarshal.AsBytes(a.Cells.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b.Cells.AsSpan())) &&
        a.CornerDependencies.SequenceEqual(b.CornerDependencies) && a.EdgeSubdivisions.SequenceEqual(b.EdgeSubdivisions) &&
        a.Records.Count == b.Records.Count && a.Records.Zip(b.Records).All(pair => Same(pair.First, pair.Second));

    // A list that is not compared here keeps two records apart, because a record compares its lists by reference.
    static bool Same(MapTopologyRecord a, MapTopologyRecord b) => (a, b) switch
    {
        (MapSurfaceSeam x, MapSurfaceSeam y) => Same(x.Pairs, y.Pairs) && x == y with { Pairs = x.Pairs },
        (MapBoundaryChain x, MapBoundaryChain y) => Same(x.Vertices, y.Vertices) && x == y with { Vertices = x.Vertices },
        (MapCavePortal x, MapCavePortal y) => Same(x.Interval, y.Interval) && x == y with { Interval = x.Interval },
        (MapHorizontalOpening x, MapHorizontalOpening y) => Same(x.SlotCells, y.SlotCells) && x == y with { SlotCells = x.SlotCells },
        (MapSpaceFootprint x, MapSpaceFootprint y) => Same(x.SlotCells, y.SlotCells) && x == y with { SlotCells = x.SlotCells },
        (MapVerticalLink x, MapVerticalLink y) => Same(x.Openings, y.Openings) && Same(x.Portals, y.Portals) && Same(x.GeometryOwners, y.GeometryOwners) &&
            x == y with { Openings = x.Openings, Portals = x.Portals, GeometryOwners = x.GeometryOwners },
        (MapSpaceDoc x, MapSpaceDoc y) => Same(x.DomainTags, y.DomainTags) && Same(x.Walls, y.Walls) && Same(x.Portals, y.Portals) && Same(x.Links, y.Links) &&
            x == y with { DomainTags = x.DomainTags, Walls = x.Walls, Portals = x.Portals, Links = x.Links },
        (MapPrismDomain x, MapPrismDomain y) => Same(x, y),
        _ => a == b,
    };

    // 0 and -0 are equal numbers with different bytes.
    static bool Same(MapPrismDomain x, MapPrismDomain y) =>
        BitConverter.SingleToInt32Bits(x.LowerY) == BitConverter.SingleToInt32Bits(y.LowerY) &&
        BitConverter.SingleToInt32Bits(x.UpperY) == BitConverter.SingleToInt32Bits(y.UpperY) &&
        y.Footprint is { Rings: not null } && x.Footprint.Frame == y.Footprint.Frame && Same(x.Footprint.Rects, y.Footprint.Rects) &&
        x.Footprint.Rings.Count == y.Footprint.Rings.Count &&
        x.Footprint.Rings.Zip(y.Footprint.Rings).All(pair => pair.Second is not null && Same(pair.First.Vertices, pair.Second.Vertices)) &&
        x == y with { Footprint = x.Footprint };

    static bool Same<T>(IReadOnlyList<T> a, IReadOnlyList<T>? b) => a is T[] x && b is T[] y
        ? x.AsSpan().SequenceEqual(y) : b is not null && a.SequenceEqual(b);
}
