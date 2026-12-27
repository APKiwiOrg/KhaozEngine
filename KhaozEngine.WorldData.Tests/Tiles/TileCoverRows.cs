using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverSampleOracle;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays the foliage steps with the frozen sample over live documents, catalogs and layers.</summary>
internal static class TileCoverRows
{
    private const int Side = 4;

    private static readonly string[] Names = ["height", "normal.x", "normal.y", "normal.z", "density", "reason", "visible_material"];

    internal static TileRowFrame Replay(TileCommand command)
    {
        if (TileChannelTables.Folder is { } folder)
            TileChannelTables.Write(folder, command.Step, "samples", ["answer", .. Names],
                CoverOracle.Read(command).Select((row, answer) => ((int[])[answer], row)).Where(found => found.row.Length == Names.Length));
        return TileOracleTests.AssertRows(command, TileUnbuildableSteps.Rows(command, Answers(command)));
    }

    private static IEnumerable<TileRow[]> Answers(TileCommand command)
    {
        var live = new TileWorldDocument();
        foreach (var scene in CoverOracle.ReadScenes(command, out var queries))
        {
            var catalogs = Apply(live, scene);
            var layers = scene.Layers.Select(Authored).ToArray();
            var objects = Objects(live, catalogs);
            foreach (var query in queries) yield return Answer(live, catalogs, layers[query.Layer], objects, query);
        }
    }

    internal static TileWorldCatalogs Apply(TileWorldDocument live, CoverOracle.Scene scene)
    {
        int[] keys = [.. scene.Placed.Archetypes.Select(model => model.Key)];
        var catalogs = TilePlacementParityTests.Apply(live, scene.Placed, TileWorldCatalogs.Merge(
            [TileKeyedCatalogs.Load(keys), .. scene.Materials.Select(row => TileWaterChannelRows.Labelled(row.Key, "cover"))]));
        foreach (var (key, id, kind) in scene.Materials)
            (catalogs.Materials[(ushort)key].Id, catalogs.Materials[(ushort)key].Kind) = ((ushort)id, (GroundMaterialKind)kind);
        for (int i = 0; i < keys.Length; i++)
        {
            var model = catalogs.Archetypes[TileKeyedCatalogs.Id(keys[i])!];
            (model.CollisionKind, model.Tags) = ((TileCollisionKind)scene.Collisions[i], scene.ModelTags[i]?.ToList()!);
        }
        foreach (var (region, tags) in scene.Placed.World.Heights.Regions.Zip(scene.ObjectTags))
            foreach (var (placed, row) in live.GetRegion(new(region.Coord.Rx, region.Coord.Rz))!.Objects.Zip(tags))
                placed.Tags = row?.ToList()!;
        live.UnloadedRegionHashes.Clear();
        foreach (var key in scene.Unloaded) live.UnloadedRegionHashes.Add(new(key.Rx, key.Rz), "AbC");
        return catalogs;
    }

    private static TileFoliageLayer Authored(Layer layer) => new("cover", layer.Plane, layer.OriginX, layer.OriginZ, layer.CellSize,
        layer.Width, layer.Height, layer.Density, 1, 1f, 1f, 1f, 0f, [new("grass", 1f)], layer.AllowedUnderlays.Select(key => (ushort)key),
        layer.ExcludeIndoors, layer.ExcludeSolidObjects, layer.DoorClearance, layer.EdgeFade);

    internal static Layer Values(TileFoliageLayer layer) => new(layer.Plane, layer.OriginX, layer.OriginZ, layer.CellSize, layer.Width,
        layer.Height, layer.CopyDensity(), [.. layer.AllowedUnderlays], layer.ExcludeIndoors, layer.ExcludeSolidObjects, layer.DoorClearance,
        layer.EdgeFade);

    internal static Placed[] Objects(TileWorldDocument live, TileWorldCatalogs catalogs) =>
    [
        .. from placed in live.AllObjects()
           let model = catalogs.Archetype(placed.ArchetypeId)
           where model is not null
           select new Placed(placed.X, placed.Z, placed.Rotation, placed.Plane, model.SizeX, model.SizeZ, (int)model.CollisionKind, model.IsRoof,
               placed.Tags?.ToArray(), model.Tags?.ToArray()),
    ];

    private static TileRow[] Answer(TileWorldDocument live, TileWorldCatalogs catalogs, TileFoliageLayer layer, Placed[] objects,
        CoverOracle.Query query)
    {
        try
        {
            int west = (int)MathF.Floor(query.X / live.TileSize) - 1, south = (int)MathF.Floor(-query.Z / live.TileSize) - 1;
            return CoverOracle.Fields(SampleDetailed(new(Around(live, catalogs, west, south, Side, layer.Plane), Values(layer), objects, query.Smooth),
                query.X, query.Z));
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    internal static Ground Around(TileWorldDocument live, TileWorldCatalogs catalogs, int west, int south, int side, int plane) =>
        new(live.TileSize, west, south, side, [.. Enumerable.Range(0, side * side).Select(i => Cell(live, west + i % side, south + i / side, plane))],
            [.. catalogs.Materials.Where(row => row.Value.Kind == GroundMaterialKind.Water).Select(row => (int)row.Key)]);

    private static Tile Cell(TileWorldDocument live, int x, int z, int plane) => new(live.GetRegion(RegionCoord.Of(x, z)) is not null,
        live.GetUnderlay(x, z, plane), live.GetOverlay(x, z, plane), (int)live.GetOverlayShape(x, z, plane), live.GetOverlayRotation(x, z, plane),
        (int)live.GetSettings(x, z, plane), live.CornerHeightCm(x, z, plane));
}
