using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

[Collection("Scene trace demand observers")]
public sealed partial class MapSceneAcquisitionTraceTests
{
    [Theory]
    [InlineData("cave")]
    [InlineData("ledge")]
    [InlineData("river")]
    [InlineData("rooms")]
    [InlineData("shore")]
    [InlineData("stacked")]
    [InlineData("yard")]
    public void Shipped_scene_windows(string name)
    {
        string folder = Path.Combine(MapScenesStorage.Fixtures, name);
        var doc = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
        var assets = MapScenesStorage.ReadAssets(folder, doc);
        var trace = new StringBuilder();
        foreach (string storage in new[] { "whole", "tiled", "tiled-resident" })
        {
            using var source = Open(folder, doc, storage);
            var capture = MapSceneSource.Capture(source, assets);
            Row(trace, "O", storage, MapSceneTraceRow.Capture(capture));
            var scene = Assert.IsType<MapSceneSource>(capture.Source);
            foreach (var (label, scope) in Windows(name, doc, source.Tiles.TileSize, storage))
                Window(trace, storage, label, scene, scope, full: (name is "river" or "stacked") && storage == "whole" && label == "all");
        }
        Compare("scene-windows-" + name + ".tsv", trace);
    }

    /// <summary>A public map with one record in a far patch. The yard also paints its ground with a building.</summary>
    [Fact]
    public void Scene_windows_beside_a_far_record()
    {
        var trace = new StringBuilder();
        foreach (var (map, record) in new[]
        {
            ("shore", FarRecord.StripOfANearChain), ("yard", FarRecord.ChainOfOtherGround), ("yard", FarRecord.StripOfANearChain),
            ("shore", FarRecord.StripOfTwoWindows), ("shore", FarRecord.WallsOfTwoWindows), ("shore", FarRecord.WallOfTwoPoses), ("shore", FarRecord.RingWithAPose), ("shore", FarRecord.RingOverNoGround),
            ("shore", FarRecord.RingMovedOverNoGround), ("shore", FarRecord.LineBehindARow), ("shore", FarRecord.LineBesideTheWindow),
            ("shore", FarRecord.WallOfAMovedLine), ("shore", FarRecord.WallBeforeItsMovedLine), ("shore", FarRecord.WallsOfUnreadLines), ("shore", FarRecord.WallBehindHeights), ("shore", FarRecord.SeamAndPortalOnMovedGround),
        })
        {
            var (document, _) = MapScenesFarPatch.Build(map, record);
            Assert.Equal(MapSceneStatus.CompleteForScope, Beside(trace, map, record.ToString(), document, MapScenesFarPatch.Window(record)));
        }
        foreach (var way in new[] { LineWay.FarPatch, LineWay.FarPatchAndCeiling, LineWay.SlotsBeside })
            Assert.Equal(MapSceneStatus.CompleteForScope, Beside(trace, "shore", $"Way{way}", MapScenesThroughLine.Build(way).Document, MapScenesThroughLine.Window));
        foreach (var cells in Enum.GetValues<FineCells>())
            Assert.Equal(MapSceneStatus.CompleteForScope, Beside(trace, "shore", $"Cells{cells}", MapScenesFineFloor.Build(cells).Document, MapScenesFineFloor.Window));
        Compare("scene-windows-far-record.tsv", trace);
    }

    [Fact]
    public void Scene_windows_that_end_beside_a_patch()
    {
        var trace = new StringBuilder();
        foreach (var border in Enum.GetValues<BorderCase>())
        {
            var (map, document, _, window) = MapScenesBorders.Build(border);
            Assert.Equal(MapSceneStatus.CompleteForScope, Beside(trace, map, border.ToString(), document, window, full: true));
        }
        Compare("scene-windows-border.tsv", trace);
    }

    /// <summary>Rows of five and of twelve rooms and rows of moved houses, whose windows cost the same, and rooms inside each other up to the limit of the depth and one further.</summary>
    [Fact]
    public void Scene_windows_at_the_end_of_a_row_of_rooms()
    {
        var trace = new StringBuilder();
        foreach (var (rooms, toTheWest, lead, posed) in new[]
        {
            (5, false, RowLead.Walls | RowLead.Stairs | RowLead.Parents, false), (12, false, RowLead.Walls | RowLead.Stairs | RowLead.Parents, false),
            (5, true, RowLead.Walls | RowLead.Stairs, true), (12, true, RowLead.Walls | RowLead.Stairs, true),
            (9, true, RowLead.Parents, false), (10, true, RowLead.Parents, false),
        })
        {
            string label = FormattableString.Invariant($"{(toTheWest ? "East" : "West")}End{rooms}");
            Assert.All(Beside(trace, "shore", MapScenesRoomRow.Build(rooms, toTheWest, lead, posed).Document,
                [(label, MapScenesRoomRow.Window(toTheWest, floorsAlone: false)), (label + "ByItsFloors", MapScenesRoomRow.Window(toTheWest, floorsAlone: true))], full: true),
                status => Assert.Equal(rooms == 10 ? MapSceneStatus.CapacityExceeded : MapSceneStatus.CompleteForScope, status));
        }
        foreach (int houses in new[] { 50, 200 })
            Assert.All(Beside(trace, "shore", MapScenesThroughLine.Row(houses).Document,
                [.. new[] { ("First", 0), ("Middle", houses / 2), ("Last", houses - 1) }.Select(w => (FormattableString.Invariant($"Houses{houses}{w.Item1}"), MapScenesThroughLine.House(w.Item2, 0, pages: 96)))]),
                status => Assert.Equal(MapSceneStatus.CompleteForScope, status));
        Assert.All(Beside(trace, "shore", MapScenesThroughLine.Row(10, posed: false).Document,
            [("StillHousesFirst", MapScenesThroughLine.House(0, 0, new MapQueryLimits().MaxPageReads)),
             ("StillHousesMiddle", MapScenesThroughLine.House(5, 0, new MapQueryLimits().MaxPageReads)),
             ("StillHousesLast", MapScenesThroughLine.House(9, 0, new MapQueryLimits().MaxPageReads))]),
            status => Assert.Equal(MapSceneStatus.CompleteForScope, status));
        foreach (int side in new[] { 8, 12 })
            Assert.Equal(side == 8 ? MapSceneStatus.CompleteForScope : MapSceneStatus.CapacityExceeded,
                Beside(trace, "shore", FormattableString.Invariant($"Block{side}"), MapScenesThroughLine.Block(side).Document, MapScenesThroughLine.House(side / 2, side / 2, pages: 128)));
        Compare("scene-windows-rows.tsv", trace);
    }

    /// <summary>A building whose walls and stairs are stored away from where they stand, as it is placed and unpacked.</summary>
    [Fact]
    public void Scene_windows_through_the_walls_of_a_tower()
    {
        var trace = new StringBuilder();
        foreach (bool unpacked in new[] { false, true })
        {
            string end = unpacked ? "Unpacked" : "";
            Assert.All(Beside(trace, "yard", MapScenesWalledTower.Build(unpacked).Document,
                [("Middle" + end, MapScenesWalledTower.Middle), ("Beside" + end, MapScenesWalledTower.Beside), ("Around" + end, MapScenesWindow.Create(18, -14, 34, 2))], full: true),
                status => Assert.Equal(MapSceneStatus.CompleteForScope, status));
        }
        Compare("scene-windows-tower.tsv", trace);
    }

    /// <summary>What stands beyond all floors of a building, stored with its floor and with a patch that no window reads.</summary>
    [Fact]
    public void Scene_windows_over_a_porch()
    {
        var trace = new StringBuilder();
        foreach (bool withTheFloor in new[] { false, true })
            Assert.All(Beside(trace, "yard", MapScenesPorch.Build(unpacked: false, withTheFloor).Document,
                [.. MapScenesPorch.Places.Select(p => (p.Name + (withTheFloor ? "WithTheFloor" : ""), MapScenesPorch.At(p.X, p.Z))), (nameof(MapScenesPorch.BesideEverything), MapScenesPorch.BesideEverything)], full: true),
                status => Assert.Equal(MapSceneStatus.CompleteForScope, status));
        Compare("scene-windows-porch.tsv", trace);
    }

    /// <summary>A room whose ring is stored in another patch. Each window reads one of the two.</summary>
    [Fact]
    public void Scene_windows_over_a_room_without_its_ring()
    {
        var trace = new StringBuilder();
        foreach (var (label, moves) in new[] { ("RingAway", new[] { MapScenesPartedRoom.RingAway }), ("BothAway", [MapScenesPartedRoom.RingAway, MapScenesPartedRoom.RoomUp]) })
            Assert.All(Beside(trace, "shore", MapSurfaceIncidenceCase.Text(MapScenesPartedRoom.Build(moves).Document),
                [(label + "OverTheRoom", MapScenesPartedRoom.OverTheRoom), (label + "OverTheRing", MapScenesPartedRoom.OverTheRing)]), status => Assert.Equal(MapSceneStatus.Corrupt, status));
        Compare("scene-windows-parted.tsv", trace);
    }

    /// <summary>The seats of plants and the window that they belong to each bring ground that the other does not find.</summary>
    [Fact]
    public void Scene_windows_with_seats_elsewhere()
    {
        var trace = new StringBuilder();
        foreach (var (label, record, window, seats) in new[]
        {
            ("RingOverASeat", FarRecord.RingOverNoGround, Scope(-1, -1, 2, 2), new[] { Scope(1, 0, 1, 0).Surfaces, Scope(81, -1, 81, -1).Surfaces }),
            ("WindowOverTheFarPatch", FarRecord.RingWithAPose, Scope(1281, -3, 1283, -1), [Scope(1, 0, 1, 0).Surfaces]),
        })
        {
            Row(trace, "S", MapSceneTraceRow.Json(seats.Select(seat => seat.LocalMin)));
            Assert.Equal(MapSceneStatus.CompleteForScope, Beside(trace, "shore", label, MapScenesFarPatch.Build("shore", record).Document, window with { Channels = 0 }, seats: seats));
        }
        var movedPaint = MapDocumentFile.Load(MapPageTrace.Fixture("paint-search/paint-on-moved-floor.json"));
        var (_, assets, _) = MapScenesBuilder.Build("yard");
        movedPaint.NativeAssets = assets.Roots.ToList();
        var floorOnly = Scope(138.125f, 10.375f, 138.625f, 10.875f);
        floorOnly = floorOnly with { Surfaces = floorOnly.Surfaces with { Roles = [MapSurfaceRole.SupportFloor] } };
        var plantSeat = Scope(138.375f, 10.625f, 138.375f, 10.625f).Surfaces;
        Row(trace, "S", MapSceneTraceRow.Json(new[] { plantSeat.LocalMin }));
        Assert.Equal(MapSceneStatus.CompleteForScope, Beside(trace, "yard", "PaintedFoliageSeat", movedPaint,
            floorOnly with { Channels = 0 }, seats: [plantSeat]));
        movedPaint.Placements.Add(new MapPlacement
        {
            Id = "paint-seat", Kind = "item", AssetId = "item", X = 138.375f, Z = 10.625f,
            Y = null, Scale = 1, NumericId = ++movedPaint.NumericIdHighWaterMark,
            SupportBinding = new(MapSupportBindingKind.Surface, "translated-floor", null, null, null, null),
        });
        var placementWindow = Scope(136.375f, 8.625f, 140.375f, 12.625f);
        Assert.Equal(MapSceneStatus.CompleteForScope, Beside(trace, "yard", "PaintedPlacementSeat", movedPaint,
            placementWindow with
            {
                Surfaces = placementWindow.Surfaces with { Roles = [MapSurfaceRole.SupportFloor] },
                Channels = MapSceneChannels.Placements,
            }));
        Compare("scene-windows-seats.tsv", trace);
    }

    /// <summary>What a window asks for by the slots of a moved floor or ceiling. Four of the maps are there as tiles too, with the text of each file in the row.</summary>
    [Fact]
    public void Scene_windows_over_the_slots_of_moved_ground()
    {
        var trace = new StringBuilder();
        foreach (var slot in Enum.GetValues<SlotCase>())
        {
            var (document, assets) = MapScenesMovedSlots.Build(slot);
            Assert.Equal(MapSceneStatus.CompleteForScope, Beside(trace, MapScenesMovedSlots.Assets(slot), slot.ToString(), document, MapScenesMovedSlots.Window, full: true));
            if (slot is not (SlotCase.StairsOnAFloor or SlotCase.WallOnAFloor or SlotCase.StairsOnACeiling or SlotCase.StairsOnACeilingOfABuilding)) continue;
            DirectoryInfo folder = Directory.CreateTempSubdirectory("khaoz-moved-slots-");
            try
            {
                MapDocumentFile.SaveTiled(document, folder.FullName);
                TiledRow(trace, MapScenesMovedSlots.Assets(slot), folder);
                using var source = MapDocumentSource.OpenTiled(folder.FullName);
                Assert.Equal(MapSceneStatus.CompleteForScope, Window(trace, "tiled", slot + "AsTiles", MapScenesWindow.Open(source, assets), MapScenesMovedSlots.Window, full: true).Status);
            }
            finally { folder.Delete(recursive: true); }
        }
        Compare("scene-windows-slots.tsv", trace);
    }

    [Fact]
    public void Scene_slot_search_refuses_the_next_tiled_patch_by_bytes()
    {
        var (document, assets, scope) = MapScenesMovedSlots.ByteCeiling();
        const long limit = 4488;
        const long requested = 4740;
        DirectoryInfo folder = Directory.CreateTempSubdirectory("khaoz-slot-byte-ceiling-");
        try
        {
            MapDocumentFile.SaveTiled(document, folder.FullName);
            using var source = MapDocumentSource.OpenTiled(folder.FullName);
            var scene = MapScenesWindow.Open(source, assets);
            var native = Assert.IsType<MapStoredSurfaceSource>(source.SceneSurfaces);
            Assert.Equal(2, native.Index.Directory.Where(d => d.SurfaceId == "probe-vault").Sum(d => native.Index.DirectoryPages[d.Sha256].Count));
            var admission = new MapSceneAdmission(new(), foliageLimits: new MapFoliageContextLimits(MaxSourceUtf8Bytes: limit));
            var result = MapSceneAcquisition.Run(scene, scope, admission);
            Assert.Equal(MapSceneStatus.CapacityExceeded, result.Status);
            Assert.Equal(new MapSceneCapacity(nameof(MapFoliageContextLimits.MaxSourceUtf8Bytes), requested, limit), result.Capacity);
            var trace = new StringBuilder();
            TiledRow(trace, "yard", folder);
            Row(trace, limit, requested, (int)(scope.Surfaces.LocalMin.X + .25f), (int)(scope.Surfaces.LocalMin.Y + .25f));
            Compare("scene-windows-slot-bytes.tsv", trace);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void Scene_opens_at_its_exact_selected_resource_limit()
    {
        var (document, assets, scope) = MapScenesMovedSlots.SelectedResourceCeiling();
        const int count = 555;
        DirectoryInfo folder = Directory.CreateTempSubdirectory("khaoz-scene-resource-ceiling-");
        try
        {
            MapDocumentFile.SaveTiled(document, folder.FullName);
            using var source = MapDocumentSource.OpenTiled(folder.FullName);
            foreach (int limit in new[] { count, count - 1 })
            {
                var limits = new MapSceneLimits(MaxSelectedResources: limit);
                var scene = Assert.IsType<MapSceneSource>(MapSceneSource.Capture(source, assets, limits).Source);
                var result = MapSceneAcquisition.Run(scene, scope, new MapSceneAdmission(limits));
                using var owned = result.Scene?.PreparationOwnership;
                if (limit == count)
                {
                    Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
                    Assert.NotNull(result.Scene);
                }
                else
                {
                    Assert.Equal(MapSceneStatus.CapacityExceeded, result.Status);
                    Assert.Equal(new MapSceneCapacity(nameof(MapSceneLimits.MaxSelectedResources), count, limit), result.Capacity);
                }
            }
            var trace = new StringBuilder();
            TiledRow(trace, "yard", folder);
            Row(trace, count, scope.Surfaces.LocalMin.X, scope.Surfaces.LocalMin.Y, scope.Surfaces.LocalMax.X, scope.Surfaces.LocalMax.Y);
            Compare("scene-windows-slot-selected-resources.tsv", trace);
        }
        finally { folder.Delete(recursive: true); }
    }

    static void TiledRow(StringBuilder trace, string assetSet, DirectoryInfo folder) =>
        Row(trace, ["F", assetSet, .. folder.GetFiles("*.json", SearchOption.AllDirectories).OrderBy(f => f.FullName, StringComparer.Ordinal).SelectMany(f => new[]
            { Path.GetRelativePath(folder.FullName, f.FullName).Replace('\\', '/'), File.ReadAllText(f.FullName).Replace("\\", "\\\\").Replace("\n", "\\n") })]);

    /// <summary>Windows that need the cells of floors whose cells have a size with many digits.</summary>
    [Fact]
    public void Scene_windows_over_cells_of_many_digits()
    {
        var trace = new StringBuilder();
        foreach (var (cell, slot) in MapScenesUnevenCells.FarFloors)
            Assert.Equal(MapSceneStatus.CompleteForScope, Beside(trace, "shore", $"Far{cell.Numerator}By{cell.Denominator}At{slot}", MapScenesUnevenCells.Far(cell, slot).Document, MapScenesUnevenCells.UnderTheLoft));
        Assert.Equal(MapSceneStatus.CompleteForScope, Beside(trace, "shore", "UpToJustBesideAMetre", MapScenesUnevenCells.Far(new(33333333, 100000000), 5).Document, MapScenesUnevenCells.UpToJustBesideAMetre));
        Assert.Equal(MapSceneStatus.CompleteForScope, Beside(trace, "shore", "Cave", MapScenesUnevenCells.Cave().Document, MapScenesUnevenCells.InTheCave));
        Compare("scene-windows-uneven-cells.tsv", trace);
    }

    static MapSceneStatus Beside(StringBuilder trace, string map, string label, MapDocument document, MapSceneScope scope, bool full = false, IReadOnlyList<MapSurfaceScope>? seats = null) =>
        Beside(trace, map, document, [(label, scope)], full, seats).Single();

    static MapSceneStatus[] Beside(StringBuilder trace, string map, MapDocument document, (string Label, MapSceneScope Scope)[] windows, bool full = false, IReadOnlyList<MapSurfaceScope>? seats = null) =>
        Beside(trace, map, JsonNode.Parse(MapDocumentFile.SaveText(document))!.ToJsonString(), windows, full, seats);

    static MapSceneStatus[] Beside(StringBuilder trace, string map, string json, (string Label, MapSceneScope Scope)[] windows, bool full = false, IReadOnlyList<MapSurfaceScope>? seats = null)
    {
        using var source = MapDocumentSource.FromDocument(MapDocumentFile.LoadText(json));
        var assets = MapScenesStorage.ReadAssets(Path.Combine(MapScenesStorage.Fixtures, map), source.Manifest);
        return [.. windows.Select((window, i) =>
        {
            var roles = window.Scope.Surfaces.Roles;
            if (roles.Count != Enum.GetValues<MapSurfaceRole>().Length) Row(trace, "R", string.Join(',', roles.Select(role => (int)role)));
            MapQueryLimits limits = window.Scope.Surfaces.Limits, usual = new();
            if ((limits.MaxPageReads, limits.MaxCandidatePatches) != (usual.MaxPageReads, usual.MaxCandidatePatches))
                Row(trace, "P", limits.MaxPageReads, limits.MaxCandidatePatches);
            if (i == 0) Row(trace, "M", map, json);
            return Window(trace, map, window.Label, MapScenesWindow.Open(source, assets), window.Scope, full, seats: seats).Status;
        })];
    }

    static MapDocumentSource Open(string folder, MapDocument doc, string storage)
    {
        string tiled = Path.Combine(folder, "tiled");
        return storage switch
        {
            "whole" => MapDocumentSource.FromDocument(doc),
            "tiled" => MapDocumentSource.OpenTiled(tiled, MapScenesStorage.Verify()),
            "tiled-resident" => MapDocumentSource.FromDocument(MapDocumentFile.LoadTiled(tiled, MapScenesStorage.Verify())),
            _ => throw new ArgumentOutOfRangeException(nameof(storage)),
        };
    }

    static IEnumerable<(string Label, MapSceneScope Scope)> Windows(string map, MapDocument doc, float tileSize, string storage)
    {
        var bounds = doc.Bounds;
        yield return ("all", Scope(bounds.MinX - 1, bounds.MinZ - 1, bounds.MaxX + 1, bounds.MaxZ + 1));
        yield return ("building", MapScenesWindow.Border(map));
        if (storage == "tiled-resident") yield break;
        yield return ("corner", Scope(bounds.MinX - 1, bounds.MinZ - 1, bounds.MinX + 1, bounds.MinZ + 1));
        float seam = MathF.Ceiling(bounds.MinX / tileSize) * tileSize;
        yield return ("seam", Scope(seam - 0.25f, -4, seam + 0.25f, 4));
        yield return ("empty", Scope(bounds.MaxX + 30, bounds.MaxZ + 30, bounds.MaxX + 31, bounds.MaxZ + 31));
        var local = MapScenesWindow.Full;
        if (storage == "whole")
            foreach (var channel in Enum.GetValues<MapSceneChannels>().Where(c => c != MapSceneChannels.All))
                yield return (channel.ToString(), local with { Channels = channel });
        yield return ("height", local with { Surfaces = local.Surfaces with { MinY = 0, MaxY = 3 } });
        yield return ("rooms", local with { Surfaces = local.Surfaces with { SpaceIds = ["outside", "west/room", "east/room"] } });
        if (map == "ledge") yield return ("to-the-pier", Scope(-4, -4, 70, 4));
        if (map != "yard") yield break;
        yield return ("moved-pool", MapScenesWindow.MovedPool);
        yield return ("pool-before-move", MapScenesWindow.PoolBeforeMove);
    }

    static MapSceneScope Scope(float x, float z, float endX, float endZ) =>
        new(new(WorldFrame.Origin, new(x, z), new(endX, endZ), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
            new(x, -128, z, endX, 128, endZ), MapSceneChannels.All);

    static MapScopedSceneResult Window(StringBuilder text, string storage, string label, MapSceneSource scene,
        MapSceneScope scope, bool full = false, MapSceneAdmission? admission = null, IReadOnlyList<MapSurfaceScope>? seats = null)
    {
        long prepared = 0;
        MapScopedSceneResult result;
        int thread = Environment.CurrentManagedThreadId;
        using (CapacityDemandDiagnostics.Observe(demand =>
        {
            if (Environment.CurrentManagedThreadId == thread && demand.LimitName == nameof(MapSceneLimits.MaxPreparedBytes) &&
                demand.Lifetime != CapacityDemandLifetime.FinalInventory)
                prepared = Math.Max(prepared, (long)demand.Requested);
        }))
            result = seats is not null ? MapSceneAcquisition.Run(scene, scope, new(scene.Data.Limits), new([], new HashSet<MapSceneResourceKey>(), seats))
                : admission is null ? scene.Acquire(scope) : MapSceneAcquisition.Run(scene, scope, admission);
        try
        {
            Row(text, "W", storage, label, (int)scope.Channels, MapSceneTraceRow.Json(scope.DrawBounds),
                MapSceneTraceRow.Json(scope.MotionPaddingMetres), MapSceneTraceRow.Json(scope.Surfaces.LocalMin),
                MapSceneTraceRow.Json(scope.Surfaces.LocalMax), MapSceneTraceRow.Json(scope.Surfaces.MinY),
                MapSceneTraceRow.Json(scope.Surfaces.MaxY), MapSceneTraceRow.Json(scope.Surfaces.SpaceIds),
                MapSceneTraceRow.Window(result, prepared, full));
            return result;
        }
        finally { result.Scene?.PreparationOwnership?.Dispose(); }
    }

    static void Row(StringBuilder text, params object[] fields) =>
        text.AppendJoin('\t', fields.Select(field => Convert.ToString(field, CultureInfo.InvariantCulture))).Append('\n');

    static void Compare(string fixture, StringBuilder text)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_SCENE_OUTPUT") is { } output)
            File.WriteAllText(Path.Combine(output, fixture), text.ToString());
        else
            Assert.Equal(File.ReadAllText(MapPageTrace.Fixture(fixture)).ReplaceLineEndings("\n"), text.ToString());
    }
}

[CollectionDefinition("Scene trace demand observers", DisableParallelization = true)]
public sealed class MapSceneTraceDemandObservers;
