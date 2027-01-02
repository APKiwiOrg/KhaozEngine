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
    /// What stands in a patch that nobody has read does not count yet. A wall that lacks a line has the place of the other one.</summary>
    internal bool LiesOver(MapTopologyRecord record, Func<MapExactRect, bool> touches) => record switch
    {
        MapVerticalLink link => MapSurfaceReferences.Carriers(link).Any(c => stored(c) is { } carrier and not MapVerticalLink && LiesOver(carrier, touches)),
        MapWallStrip wall => Touches(MapSurfaceReferences.Carriers(wall).Select(stored).OfType<MapBoundaryChain>().SelectMany(Points), touches),
        _ => Touches(Points(record), touches),
    };
    static bool Touches(IEnumerable<MapExactXz> points, Func<MapExactRect, bool> touches) => points.ToArray() is { Length: > 0 } corners && touches(MapEffectiveGeometry.Bounds(corners));

    /// <summary>The patches that nobody has read and that can tell the place of a wall or a link.</summary>
    internal IEnumerable<MapPatchKey> Elsewhere(MapTopologyRecord record) => MapSurfaceReferences.Carriers(record).SelectMany(c =>
        !read(c.Anchor) ? [c.Anchor] : stored(c) is MapWallStrip wall ? Elsewhere(wall) : []);

    /// <summary>True when the slot of a patch or one of the eight slots around it lies over the ground that <paramref name="touches"/> knows, at their real place.</summary>
    internal bool IsNear(MapPatchKey key, Func<MapExactRect, bool> touches)
    {
        const long last = long.MaxValue / MapPatchKey.SlotCells;
        MapLatticeFrame lattice = frame(key.SurfaceId);
        MapResourceTransform? stands = pose(MapPrefabChildKind.Surface, key.SurfaceId);
        var (x, endX) = Around(key.SlotX);
        var (z, endZ) = Around(key.SlotZ);
        return Touches(new[] { (x, z), (endX, z), (endX, endZ), (x, endZ) }.Select(corner =>
        {
            var local = lattice.WorldXz(MapLatticeAddress.Corner(corner.Item1, corner.Item2));
            return stands?.Xz(local) ?? local;
        }), touches);

        static (long From, long To) Around(long slot) => ((Math.Max(slot, 1 - last) - 1) * MapPatchKey.SlotCells, (Math.Min(slot, last - 2) + 2) * MapPatchKey.SlotCells);
    }

    /// <summary>Points of a record of its own whose box is the box of the record. Cells side by side give the corners of their rectangle alone.</summary>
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
        // The end of the last column has no address. The check of the whole view refuses such ground, so this leaves it to that check.
        IEnumerable<MapExactXz> Cells(MapPatchKey key, IReadOnlyList<int> cells) => MapSurfaceRanges.EveryCellIsExact(key)
            ? MapSurfaceRanges.Blocks(key, cells).SelectMany(block =>
            {
                Stand(key.SurfaceId);
                return MapEffectiveGeometry.Corners(lattice!, stands, block);
            })
            : cells.SelectMany(cell =>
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
