using System;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapScenes;

public enum FarRecord
{
    ChainOfOtherGround, StripOfANearChain, StripOfTwoWindows, WallsOfTwoWindows, WallOfTwoPoses, RingWithAPose, RingOverNoGround, RingMovedOverNoGround, LineBehindARow, LineBesideTheWindow,
}

/// <summary>Puts a patch 1280 metres to the east of a map. It stores the space around the outdoor space of the map, so every window over the map reads it for that record alone.</summary>
internal sealed class MapScenesFarPatch
{
    internal const string Ring = "far-room-domain", PosedWall = "posed-wall";
    readonly MapDocument _document;
    readonly MapSurfaceSet _set;
    readonly MapSurfacePatch _ledge;
    internal MapSurfacePatch Near { get; }
    internal MapSurfacePatch Far { get; }

    internal MapScenesFarPatch(MapDocument document)
    {
        _document = document;
        _set = document.Surfaces;
        Near = _set.Patches.Values.Single(p => p.Records.Exists(Outdoor));
        Far = Add("far", MapSurfaceRole.SupportFloor, 1280, 100);
        _ledge = Add("far-ledge", MapSurfaceRole.SupportFloor, 1280, 400);
        Far.Records.Add(Exterior("world"));
        int outside = Near.Records.FindIndex(Outdoor);
        Near.Records[outside] = (MapSpaceDoc)Near.Records[outside] with { Parent = new("world", Far.Key) };
    }

    /// <summary>A public map with one more record in that patch.</summary>
    internal static (MapDocument Document, MapAssetClosure Assets) Build(string map, FarRecord record)
    {
        var (document, assets, _) = MapScenesBuilder.Build(map);
        new MapScenesFarPatch(document).Store(record);
        MapScenesBuilder.Seal(document);
        return (document, assets);
    }

    internal static string Text(string map, FarRecord record) => JsonNode.Parse(MapDocumentFile.SaveText(Build(map, record).Document))!.ToJsonString();

    internal void Store(FarRecord record)
    {
        switch (record)
        {
            case FarRecord.ChainOfOtherGround: Far.Records.Add(Edge("far-edge", _ledge)); break;
            case FarRecord.StripOfANearChain: Wall(Near); break;
            case FarRecord.StripOfTwoWindows: StoreWallBehind("floor", 64); break;
            case FarRecord.WallsOfTwoWindows:
                MapSurfacePatch next = Add("floor", MapSurfaceRole.SupportFloor, 64, 100);
                Far.Records.Add(Exterior("far-yard"));
                next.Records.Add(Exterior("yard") with { Parent = new("far-yard", Far.Key) });
                Wall(Near);
                Wall(next, "next");
                break;
            case FarRecord.WallOfTwoPoses:
                // Both grounds are turned by a quarter, each about its own place, and their chains meet on one line beside the shore.
                MapSurfacePatch low = Add("turned", MapSurfaceRole.SupportFloor, 384, 100), high = Add("turned-vault", MapSurfaceRole.Ceiling, 640, 700);
                low.Records.Add(Edge("turned-low", low));
                high.Records.Add(Edge("turned-high", high));
                Far.Records.Add(Strip(PosedWall, new("turned-low", low.Key), new("turned-high", high.Key)));
                _document.NativeResourceTransforms = [Turned("turned", 388), Turned("turned-vault", 644)];
                break;
            case FarRecord.RingWithAPose:
                Room(new("world", Far.Key));
                Move(1280);
                break;
            case FarRecord.RingOverNoGround:
                _ledge.Records.Add(Exterior("far-yard"));
                Room(new("far-yard", _ledge.Key));
                break;
            case FarRecord.RingMovedOverNoGround:
                _ledge.Records.Add(Exterior("far-yard"));
                Room(new("far-yard", _ledge.Key), 1280);
                Move(-1280);
                break;
            case FarRecord.LineBehindARow or FarRecord.LineBesideTheWindow:
                // The second patch of the row brings the third for the footprint at their common edge. The line touches the third from behind.
                MapSurfacePatch[] row = AddRow("floor", 64, 320, 100), deck = AddRow("deck", 256, 264, 500);
                row[2].Records.Add(new MapSpaceFootprint("row-cell", new("outside", Near.Key), row[2].Key, [0],
                    new(MapBoundKind.SupportFloor, "floor", null), new(MapBoundKind.OpenTop, null, null)));
                deck[0].Records.Add(new MapBoundaryChain("row-line", MapChainKind.SurfaceEdge, deck[0].Key,
                    [.. new[] { 256, 258 }.Select(x => new MapChainVertex(new("deck", MapLatticeAddress.Corner(x, 0)), null))]));
                break;
        }
    }

    /// <summary>The window in which the record matters.</summary>
    internal static MapSceneScope Window(FarRecord record) => MapScenesWindow.Create(-2, -2, record switch
    {
        FarRecord.ChainOfOtherGround or FarRecord.StripOfANearChain => 4,
        FarRecord.LineBehindARow => 250,
        // Half a metre before the patch under the line, which the search still finds because it looks one cell further.
        FarRecord.LineBesideTheWindow => 255.5f,
        _ => 100,
    }, 4);

    /// <summary>The near ground brings the far patch, and this other ground brings the lower chain of the wall in there.</summary>
    internal void StoreWallBehind(string ground, int x)
    {
        Wall(_ledge);
        _ledge.Records.Add(Edge("far-rail", _ledge));
        Add(ground, MapSurfaceRole.SupportFloor, x, 100).Records.Add(Strip("rail", new("far-low", _ledge.Key), new("far-rail", _ledge.Key)));
    }

    void Wall(MapSurfacePatch low, string name = "far")
    {
        MapSurfacePatch vault = Add(name + "-vault", MapSurfaceRole.Ceiling, 1280, 700);
        low.Records.Add(Edge(name + "-low", _ledge));
        vault.Records.Add(Edge(name + "-high", vault));
        Far.Records.Add(Strip(name + "-wall", new(name + "-low", low.Key), new(name + "-high", vault.Key)));
    }

    MapWallStrip Strip(string id, MapRecordRef lower, MapRecordRef upper) => new(id, lower, upper, MapStripFacing.TwoSided, Near.Cells[0].Underlay);

    // Nothing lies under this ring. The slot to the east of the shore is empty.
    void Room(MapRecordRef parent, int east = 0) =>
        MapScenesBuilder.AddRoom(Far, parent, "far-room", "lower-storey", new(east + 80, 0, east + 84, 2), 1, 3.5f);

    void Move(double east) => _document.NativeResourceTransforms = [new(MapPrefabChildKind.Record, Ring, new(east, 0, 0, 0, 1), new string('a', 64))];

    static MapStandaloneResourceTransform Turned(string surface, double z) => new(MapPrefabChildKind.Surface, surface, new(20, 0, z, Math.PI / 2, 1), new string('a', 64));

    internal MapSurfacePatch Add(string surface, MapSurfaceRole role, int x, int height) => Add(surface, role, x, x + 8, 8, height).Single();
    MapSurfacePatch[] AddRow(string surface, int from, int to, int height) => Add(surface, MapSurfaceRole.SupportFloor, from, to, 1, height);

    MapSurfacePatch[] Add(string surface, MapSurfaceRole role, int from, int to, int depth, int height)
    {
        var added = new MapSurfaceSet();
        WaterFixtures.Surface(added, surface, role, WaterFixtures.Frame, from, 0, to, depth, (_, _) => height);
        foreach (var (key, patch) in added.Patches)
        {
            for (int i = 0; i < patch.Cells.Length; i++) patch.Cells[i] = patch.Cells[i] with { Underlay = Near.Cells[0].Underlay };
            _set.Patches.Add(key, patch);
        }
        if (_set.Refs.TrueForAll(s => s.Id != surface)) _set.Refs.AddRange(added.Refs);
        return [.. added.Patches.Values];
    }

    internal static MapSpaceDoc Exterior(string id) => new(id, MapSpaceKind.Exterior, null, null, [], [], [], []);
    static bool Outdoor(MapTopologyRecord record) => record is MapSpaceDoc { Kind: MapSpaceKind.Exterior };
    static MapBoundaryChain Edge(string id, MapSurfacePatch patch) => new(id, MapChainKind.SurfaceEdge, patch.Key,
        [.. new[] { 1, 3 }.Select(x => new MapChainVertex(new(patch.Key.SurfaceId, MapLatticeAddress.Corner(patch.Key.SlotX * 64 + x, 0)), null))]);
}
