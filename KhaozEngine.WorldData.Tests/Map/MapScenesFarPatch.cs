using System;
using System.Collections.Generic;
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
    WallOfAMovedLine, WallBeforeItsMovedLine, WallsOfUnreadLines, WallBehindHeights, SeamAndPortalOnMovedGround,
}

/// <summary>Puts a patch 1280 metres to the east of a map. It stores the space around the outdoor space of the map, so every window over the map reads it for that record alone.</summary>
internal sealed class MapScenesFarPatch
{
    internal const string Ring = "far-room-domain", PosedWall = "posed-wall", MovedWall = "moved-wall", WallBehind = "moved-wall-behind", MovedSeam = "moved-seam", MovedPortal = "moved-portal";
    readonly MapDocument _document;
    readonly MapSurfaceSet _set;
    readonly MapSurfacePatch _ledge;
    MapSurfacePatch? _vault;
    internal MapSurfacePatch Near { get; }
    internal MapSurfacePatch Far { get; }

    internal MapScenesFarPatch(MapDocument document)
    {
        _document = document;
        _set = document.Surfaces;
        Near = _set.Patches.Values.Single(p => p.Records.Exists(Outdoor));
        Far = Add("far", MapSurfaceRole.SupportFloor, 1280, 100);
        _ledge = Add("far-ledge", MapSurfaceRole.SupportFloor, 1280, 400);
        StoreWorld(Near, Far);
    }

    /// <summary>Puts the space around the outdoor space of one patch into another.</summary>
    internal static MapRecordRef StoreWorld(MapSurfacePatch near, MapSurfacePatch store)
    {
        var world = new MapRecordRef("world", store.Key);
        store.Records.Add(Exterior(world.Id));
        int outside = near.Records.FindIndex(Outdoor);
        near.Records[outside] = (MapSpaceDoc)near.Records[outside] with { Parent = world };
        return world;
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
            case FarRecord.WallOfAMovedLine:
                MoveGrounds();
                Far.Records.Add(Strip(MovedWall, Line("moved-low", Near, _ledge, 100), Line("moved-high", _vault!, _vault!, 400)));
                break;
            case FarRecord.WallBeforeItsMovedLine:
                MoveGrounds();
                // The window comes to the far patch first, and only from there to the patch of the line.
                _ledge.Records.Add(Exterior("beyond"));
                Far.Records[0] = Exterior("world") with { Parent = new("beyond", _ledge.Key) };
                Far.Records.Add(Strip(MovedWall, Line("moved-low", _ledge, _ledge, 100), Line("moved-high", _vault!, _vault!, 400)));
                break;
            case FarRecord.WallsOfUnreadLines:
                MoveGrounds();
                // Nothing but the first wall names the patch of the ledge, and nothing but the second one names the patch behind it.
                Far.Records.Add(Strip(MovedWall, Line("moved-low", _ledge, _ledge, 100), Line("moved-high", _vault!, _vault!, 400)));
                MapSurfacePatch behind = Add("far-behind", MapSurfaceRole.SupportFloor, 1280, 50);
                _ledge.Records.Add(Strip(WallBehind, Line("low-behind", behind, _ledge, 50), Line("high-behind", behind, _vault!, 350)));
                break;
            case FarRecord.WallBehindHeights:
                MoveGrounds();
                // A wall beside the window has the first patch and then the ledge read for its lines. The portal of the ledge lies over the window, and its band has the heights of that first patch.
                // That one lies apart from the others, so a scene that reads the ledge whole still has it for its line alone.
                MapSurfacePatch edged = Add("far-behind", MapSurfaceRole.SupportFloor, 1600, 50);
                Store(edged, Edge("edge-behind", edged));
                Store(_ledge, Edge("edge-ledge", _ledge), Edge("band", edged));
                Far.Records.Add(Strip("wall-beside", new("edge-behind", edged.Key), new("edge-ledge", _ledge.Key)));
                Gate(_ledge, new("band", _ledge.Key));
                // Only the upper line of this wall lies over the window.
                edged.Records.Add(Strip(WallBehind, Line("low-behind", _vault!, edged, 50), Line("high-behind", _vault!, _vault!, 350)));
                break;
            case FarRecord.SeamAndPortalOnMovedGround:
                MoveGrounds();
                MapLatticeVertex[] below = [.. Moved(_ledge)], above = [.. Moved(_vault!)];
                Far.Records.Add(new MapSurfaceSeam(MovedSeam, new(_ledge.Key, below[0], below[1]), new(_vault!.Key, above[0], above[1]), [(below[0], above[0]), (below[1], above[1])]));
                Gate(Far, Line("moved-low", _ledge, _ledge, 100));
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

    static void Store(MapSurfacePatch patch, params MapTopologyRecord[] records) => patch.Records.AddRange(records);

    /// <summary>A portal over the window between the outdoors and a space of the ledge.</summary>
    void Gate(MapSurfacePatch store, MapRecordRef band)
    {
        var portal = new MapRecordRef(MovedPortal, store.Key);
        Far.Records[0] = Exterior("world") with { Portals = [new(portal, MapSide.Front)] };
        _ledge.Records.Add(Exterior("beyond") with { Portals = [new(portal, MapSide.Back)] });
        store.Records.Add(new MapCavePortal(MovedPortal, new("world", Far.Key), new("beyond", _ledge.Key), [.. Moved(_ledge)], band, null));
    }

    MapWallStrip Strip(string id, MapRecordRef lower, MapRecordRef upper) => new(id, lower, upper, MapStripFacing.TwoSided, Near.Cells[0].Underlay);

    // Nothing lies under this ring. The slot to the east of the shore is empty.
    void Room(MapRecordRef parent, int east = 0) =>
        MapScenesBuilder.AddRoom(Far, parent, "far-room", "lower-storey", new(east + 80, 0, east + 84, 2), 1, 3.5f);

    void Move(double east) => _document.NativeResourceTransforms = [new(MapPrefabChildKind.Record, Ring, new(east, 0, 0, 0, 1), new string('a', 64))];

    /// <summary>Two grounds that lie far from the window, and points of theirs that lie over it, on ground of nobody.</summary>
    void MoveGrounds()
    {
        _vault = Add("far-vault", MapSurfaceRole.Ceiling, 1280, 700);
        _document.NativeResourceTransforms = [.. new[] { _ledge, _vault }.Select(p => new MapStandaloneResourceTransform(MapPrefabChildKind.Surface, p.Key.SurfaceId, new(-East(p), 0, 0, 0, 1), new string('a', 64)))];
    }

    int East(MapSurfacePatch ground) => ground == _vault ? 640 : 512;
    IEnumerable<MapLatticeVertex> Moved(MapSurfacePatch ground) => new[] { 81, 83 }.Select(x => new MapLatticeVertex(ground.Key.SurfaceId, MapLatticeAddress.Corner(East(ground) + x, 0)));

    MapRecordRef Line(string id, MapSurfacePatch store, MapSurfacePatch ground, int height)
    {
        store.Records.Add(new MapBoundaryChain(id, MapChainKind.Authored, null, [.. Moved(ground).Select(v => new MapChainVertex(v, height))]));
        return new(id, store.Key);
    }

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
