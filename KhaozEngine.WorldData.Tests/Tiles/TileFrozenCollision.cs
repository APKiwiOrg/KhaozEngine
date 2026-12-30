using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using static KhaozEngine.Tests.WorldData.TileMapParityTests;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Bakes and rebakes a live document with the frozen collision rules.</summary>
internal static class TileFrozenCollision
{
    private const int Unknown = -2;

    internal static MapRows Bake(TileWorldDocument document, TileWorldCatalogs catalogs, bool gameRule = false) =>
        Rows(BakeOracle.Bake(Scene(document, catalogs), [], gameRule));

    /// <summary>The map after one rebake for each area in turn. A refused area throws what the frozen rule throws.</summary>
    internal static MapRows Rebake(MapRows prior, TileWorldDocument document, TileWorldCatalogs catalogs,
        params (TileRect Rect, int Plane)[] areas)
    {
        var scene = Scene(document, catalogs);
        var map = BakeOracle.NewMap(prior.PlaneCount);
        int at = 0;
        foreach (var key in prior.Keys)
        {
            MapOracle.EnsureRegion(map.Regions, prior.PlaneCount, new(key.Rx, key.Rz));
            foreach (ushort[] plane in MapOracle.Storage(map.Regions, new(key.Rx, key.Rz)))
            {
                prior.Flags.AsSpan(at, plane.Length).CopyTo(plane);
                at += plane.Length;
            }
        }
        foreach (var (rect, plane) in areas)
            RebakeOracle.Rebake(map, scene, new(rect.X, rect.Z, rect.Width, rect.Height), plane, []);
        return Rows(map);
    }

    private static MapRows Rows(BakeOracle.Map map)
    {
        var keys = MapOracle.Keys(map.Regions);
        return new(map.PlaneCount, [.. keys.Select(key => new RegionCoord(key.Rx, key.Rz))],
            [.. keys.SelectMany(key => MapOracle.Storage(map.Regions, key)).SelectMany(plane => plane)]);
    }

    private static BakeOracle.Scene Scene(TileWorldDocument document, TileWorldCatalogs catalogs)
    {
        TileRegion[] regions = [.. document.Regions.Values];
        Dictionary<string, int> keys = [];
        var archetypes = new List<BakeOracle.Archetype>();
        foreach (var (id, row) in catalogs.Archetypes)
        {
            keys.Add(id, keys.Count + 1);
            archetypes.Add(new(keys.Count, (int)row.CollisionKind, row.SizeX, row.SizeZ));
        }
        var heights = new LatticeOracle.World(document.PlaneCount, document.PlaneHeight, document.TileSize, [],
            [.. regions.Select(region => new LatticeOracle.Region(new(region.Coord.Rx, region.Coord.Rz),
                [.. region.Planes.Select(_ => new LatticeOracle.Layers(null, -1))]))]);
        CellsOracle.Ground[][] ground = [.. regions.Select(region => region.Planes
            .Select(plane => new CellsOracle.Ground(Values(plane.Underlay), null, null, null, Values(plane.Settings))).ToArray())];
        BakeOracle.Placed[][] objects = [.. regions.Select(region => region.Objects.Select(placed => new BakeOracle.Placed(
            [Key(placed.ArchetypeId), placed.X, placed.Z, placed.Plane, placed.Rotation])).ToArray())];
        return new(new(heights, ground), [.. archetypes], objects);

        int Key(string? id) => string.IsNullOrEmpty(id) ? BakeOracle.EmptyKey : keys.GetValueOrDefault(id, Unknown);

        static int[]? Values<T>(TileLayer<T>? layer) where T : unmanaged, IEquatable<T> =>
            layer is null ? null : Array.ConvertAll(layer.ToArray(), value => Convert.ToInt32(value));
    }
}
