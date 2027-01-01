using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>The ground that records cover at their real place. A wall and a link have no corners of their own and stand on other records.</summary>
internal sealed class MapRecordShapes(Func<string, MapLatticeFrame> frame, Func<MapPrefabChildKind, string, MapResourceTransform?> pose, Func<MapRecordRef, MapTopologyRecord?> stored,
    Func<MapPatchKey, bool> read)
{
    /// <summary>True when the box around a record touches the ground that <paramref name="touches"/> knows. A wall has the box around its lines, and a link lies where any record does that carries it.
    /// What stands in a patch that nobody has read does not count yet. A wall or a link that lacks a part has no place.</summary>
    internal bool LiesOver(MapTopologyRecord record, Func<MapExactRect, bool> touches) => !LacksAPart(record) && record switch
    {
        MapVerticalLink link => MapSurfaceReferences.Carriers(link).Any(c => stored(c) is { } carrier and not MapVerticalLink && LiesOver(carrier, touches)),
        MapWallStrip wall => Touches(MapSurfaceReferences.Carriers(wall).Select(stored).OfType<MapBoundaryChain>().SelectMany(Points), touches),
        _ => Touches(Points(record), touches),
    };
    bool LacksAPart(MapTopologyRecord record) => MapSurfaceReferences.Carriers(record).Any(c => read(c.Anchor) && (record is MapWallStrip ? stored(c) is not MapBoundaryChain : stored(c) is null));
    static bool Touches(IEnumerable<MapExactXz> points, Func<MapExactRect, bool> touches) => points.ToArray() is { Length: > 0 } corners && touches(MapEffectiveGeometry.Bounds(corners));

    /// <summary>The patches that nobody has read and that can tell the place of a wall or a link.</summary>
    internal IEnumerable<MapPatchKey> Elsewhere(MapTopologyRecord record) => LacksAPart(record) ? [] : MapSurfaceReferences.Carriers(record).SelectMany(c =>
        !read(c.Anchor) ? [c.Anchor] : stored(c) is MapWallStrip wall ? Elsewhere(wall) : []);

    /// <summary>The corners of a record of its own.</summary>
    internal IEnumerable<MapExactXz> Points(MapTopologyRecord record)
    {
        string? on = null;
        MapLatticeFrame? lattice = null;
        MapResourceTransform? stands = null;
        return record switch
        {
            MapPrismDomain prism => MapEffectiveGeometry.Outline(pose(MapPrefabChildKind.Record, prism.Id), prism),
            MapSpaceFootprint footprint => Cells(footprint.Lattice, footprint.SlotCells),
            MapHorizontalOpening opening => Cells(opening.Patch, opening.SlotCells),
            MapBoundaryChain chain => chain.Vertices.Select(v => Vertex(v.Vertex)),
            MapCavePortal portal => portal.Interval.Select(Vertex),
            MapSurfaceSeam seam => new[] { seam.First.From, seam.First.To, seam.Second.From, seam.Second.To }.Select(Vertex),
            _ => [],
        };

        MapExactXz Vertex(MapLatticeVertex vertex)
        {
            Stand(vertex.SurfaceId);
            var local = lattice!.WorldXz(vertex.Address);
            return stands?.Xz(local) ?? local;
        }
        IEnumerable<MapExactXz> Cells(MapPatchKey key, IReadOnlyList<int> cells) => cells.SelectMany(cell =>
        {
            Stand(key.SurfaceId);
            return MapEffectiveGeometry.CellPolygon(lattice!, stands, key, cell);
        });
        void Stand(string id)
        {
            if (on != id) (on, lattice, stands) = (id, frame(id), pose(MapPrefabChildKind.Surface, id));
        }
    }

    /// <summary>True when a record that is stored in <paramref name="patch"/> covers cells of that patch alone.</summary>
    internal static bool CoversCellsOf(MapPatchKey patch, MapTopologyRecord record) => record switch
    {
        MapSpaceFootprint footprint => footprint.Lattice == patch,
        MapHorizontalOpening opening => opening.Patch == patch,
        _ => false,
    };
}
