using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>A small scene in which one kind of thing stands many times. The native twin is map_room_growth_scene.hpp.</summary>
internal sealed class MapRoomGrowthScene
{
    static readonly MapLatticeFrame Unit = new(new(1, 1), new(1, 100), MapRowDirection.NegativeZ, MapHeightDatum.WorldY0);
    static readonly MapPatchKey Home = new("floor", 0, 0);
    readonly MapSurfaceSet _surfaces = new();
    readonly Dictionary<string, MapEffectiveTransform> _poses = new();
    readonly List<MapStoreyDoc> _storeys = [];
    readonly List<MapPrefabReference> _roofs = [];
    readonly List<MapRoofGroupDoc> _groups = [];
    readonly List<MapRoofLinkDoc> _links = [];
    readonly MapSurfacePatch _home;
    MapQueryLimits _limits = new(MaxRecordReads: 4096, MaxInspectedFaces: 65_536);

    internal MapScopedScene Scene { get; }

    internal MapRoomGrowthScene(MapSceneSource source, string thing, int count)
    {
        bool window = thing == "room-window";
        _home = window ? Patch(Home, 16, 8) : Patch(Home, 1, 1);
        _home.Records.Add(Space("cave", MapSpaceKind.Cave));
        _surfaces.Refs.Add(Surface("floor", Unit));
        if (thing is not ("limited" or "room-window"))
            Footprint("a", Home, OpenTop, OpenTop);
        Grow(thing, count);
        Add(_home);
        var context = new MapEffectiveContext(_surfaces, _poses, new string('0', 64), _storeys);
        var native = MapDocumentSurfaceSource.Capture(new MapDocument());
        IMapSurfaceSource surfaceSource = window ? new MapComposedSurfaceSource(context, native) : native;
        var view = window ? MapScopedSurfaces.Acquire(surfaceSource,
            new(WorldFrame.Origin, new(0, -8), new(16, 0), null, null, [MapSurfaceRole.SupportFloor], null, new()), [])
            : MapScopedSurfaces.CompleteEffective(context, _limits);
        var intent = new MapBuildingIntent(1, _links, _groups, [], []) { Roofs = _roofs.ToArray() };
        var placements = _roofs.Select(r => new MapResolvedPlacement(r.Id, "mesh", "roof", null, new(default, 0, 1), [])).ToArray();
        var product = new MapEffectiveResolutionProduct(context, surfaceSource,
            placements, [], null, intent, new Dictionary<string, MapExactPoint>(),
            new Dictionary<string, IReadOnlyList<MapExactPoint>>(), [], [], [], view.Scope.Limits);
        Scene = new MapScopedScene(source, new MapSceneScope(view.Scope, new(0, 0, 0, 0, 0, 0), MapSceneChannels.All),
            new MapSceneWitness("", "", "", [], [], [], [], true, false), product, view, null);
    }

    void Grow(string thing, int count)
    {
        switch (thing)
        {
            case "patches":
                Footprint("ground", Home, Floor, OpenTop);
                for (int i = 0; i < count; i++) Add(Patch(new("floor", 128 + i, 128), 1, 1));
                break;
            case "touched":
                Tiles(Unit);
                for (int i = 0; i < count; i++) Add(Patch(new("tiles", i % 64, i / 64), 1, 1));
                break;
            case "cells" or "raised" or "posed" or "posed-raised" or "charts":
                Tiles(thing == "charts" ? MapLatticeFrame.ImportedMetreCentimetre : Unit,
                    raised: thing.EndsWith("raised", StringComparison.Ordinal), legacy: thing == "charts");
                Add(Patch(new("tiles", 0, 0), 64, count / 64, new(1, 0, default, 0,
                    thing.EndsWith("raised", StringComparison.Ordinal) ? MapCellFlags.Indoor : thing == "charts" ? MapCellFlags.NoDraw : default, default)));
                if (thing is "charts" || thing.StartsWith("posed", StringComparison.Ordinal))
                    _poses.Add("Surface:tiles", new(100.1, 0, -200.2, 0.3, 1.1));
                break;
            case "faces":
                Footprint("ground", Home, Floor, OpenTop);
                foreach (var edge in Enum.GetValues<MapCellEdge>())
                    _home.EdgeSubdivisions.Add(new(0, 0, edge, count));
                break;
            case "footprints" or "bounds":
                for (int i = 0; i < count; i++)
                    Footprint(Name("f", i), Home, thing == "bounds" ? Floor : OpenTop, OpenTop);
                break;
            case "slots":
                {
                    _surfaces.Refs.Add(Surface("grid", Unit));
                    Footprint("slots", new("grid", 32, 32), OpenTop, OpenTop, Enumerable.Range(0, count).ToArray());
                    break;
                }
            case "openings" or "opened":
                {
                    _surfaces.Refs.Add(Surface("ceiling", Unit, MapSurfaceRole.Ceiling));
                    var ceiling = Patch(new("ceiling", 0, 0), 64, thing == "openings" ? 1 : count / 64);
                    Array.Clear(ceiling.Presence);
                    Add(ceiling);
                    int openings = thing == "openings" ? count : 1;
                    for (int i = 0; i < openings; i++)
                        ceiling.Records.Add(new MapHorizontalOpening(Name("o", i), ceiling.Key,
                            thing == "openings" ? [i % 64] : Enumerable.Range(0, count).ToArray()));
                    if (thing == "opened")
                    {
                        _surfaces.Refs.Add(Surface("wide", Wide));
                        Footprint("wide", new("wide", 0, 0), Floor,
                            new(MapBoundKind.HorizontalOpening, null, new(Name("o", 0), ceiling.Key)));
                    }
                    break;
                }
            case "portals":
                Chain("band", 1);
                for (int i = 0; i < count; i++) Portal(Name("p", i), "band", 1);
                break;
            case "intervals":
                Chain("band", 1);
                Portal("portal", "band", count);
                break;
            case "bands":
                for (int i = 0; i < count; i++) { Chain(Name("b", i), 1); Portal(Name("p", i), Name("b", i), 1); }
                break;
            case "segments":
                Chain("band", count);
                Portal("portal", "band", 1);
                break;
            case "room-window":
                DoorWindow(count);
                break;
            case "rooms":
                for (int i = 0; i < count; i++) Room(Name("r", i), [new(2 * i, 0, 2 * i + 1, 1)], []);
                break;
            case "rings":
                Room("room", Enumerable.Range(0, count).Select(i => new MapWaterRect(2 * i, 0, 2 * i + 1, 1)).ToArray(), []);
                break;
            case "corners" or "posed-corners":
                Room("room", [], [new(Enumerable.Range(0, count).Select(i => MapLatticeAddress.Corner(i, (long)i * i)).ToArray())]);
                if (thing == "posed-corners") _poses.Add("Record:prism-room", new(100.1, 0, -200.2, 0.3, 1.1));
                break;
            case "spaces":
                for (int i = 0; i < count; i++) _home.Records.Add(Space(Name("s", i), MapSpaceKind.Cave));
                break;
            case "links":
                for (int i = 0; i < count; i++)
                    _home.Records.Add(new MapVerticalLink(Name("l", i), Ref("cave"), Ref("cave"), [], [], []));
                break;
            case "surfaces":
                for (int i = 0; i < count; i++) _surfaces.Refs.Add(Surface(Name("s", i), Unit));
                break;
            case "storeys":
                Room("room", [new(0, 0, 1, 1)], []);
                for (int i = 0; i < count; i++) _storeys.Add(new(1, Name("s", i), "Storey", null));
                break;
            case "limited":
                _limits = new(MaxRecordReads: 0);
                for (int i = 0; i <= MapMembershipWorkLimit.Rooms; i++)
                    Room(Name("limited", i), [new(0, 0, 1, 1)], []);
                for (int i = 0; i < count; i++)
                {
                    _surfaces.Refs.Add(Surface(Name("s", i), Unit));
                    Add(Patch(new("floor", 128 + i, 128), 1, 1));
                }
                break;
            case "roofs":
                Room("room", [new(0, 0, 1, 1)], []);
                for (int i = 0; i < count; i++)
                {
                    _roofs.Add(Reference(MapPrefabChildKind.Placement, Name("r", i)));
                    _groups.Add(new(Name("g", i), [Reference(MapPrefabChildKind.Record, "room")]));
                    _links.Add(new(Name("l", i), _roofs[i], [Reference(MapPrefabChildKind.Record, "room")],
                        [Reference(MapPrefabChildKind.RoofGroup, Name("g", i))], 1.5f));
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(thing), thing, null);
        }
    }

    static readonly MapLatticeFrame Wide = Unit with { CellUnitMetres = new(4096, 1) };
    static MapBoundRef OpenTop => new(MapBoundKind.OpenTop, null, null);
    static MapBoundRef Floor => new(MapBoundKind.SupportFloor, "floor", null);
    static string Name(string kind, int index) => FormattableString.Invariant($"{kind}-{index:d4}");
    static MapRecordRef Ref(string id) => new(id, Home);
    static MapLatticeVertex Vertex(long x) => new("floor", MapLatticeAddress.Corner(x, 0));
    static MapSpaceDoc Space(string id, MapSpaceKind kind, MapRecordRef? parent = null) => new(id, kind, parent, null, [], [], [], []);
    static MapPrefabReference Reference(MapPrefabChildKind kind, string id) => new(MapPrefabReferenceScope.World, kind, id);
    static MapSurfaceRef Surface(string id, MapLatticeFrame frame, MapSurfaceRole role = MapSurfaceRole.SupportFloor) =>
        new(id, frame, role, MapPresencePolicy.Native, null, null, "");

    static MapSurfacePatch Patch(MapPatchKey key, int width, int depth, MapSurfaceCell? cell = null) => new()
    {
        Key = key, Width = width, Depth = depth, Heights = new int[(width + 1) * (depth + 1)],
        Cells = Enumerable.Repeat(cell ?? new MapSurfaceCell(1, 0, default, 0, default, default), width * depth).ToArray(),
        Presence = width * depth < 64 ? [(1UL << (width * depth)) - 1] : Enumerable.Repeat(ulong.MaxValue, width * depth / 64).ToArray(),
    };

    void Add(MapSurfacePatch patch) => _surfaces.Patches.Add(patch.Key, patch);

    void Tiles(MapLatticeFrame frame, bool raised = false, bool legacy = false)
    {
        _surfaces.Refs.Add(Surface("tiles", frame) with
        {
            PresencePolicy = legacy ? MapPresencePolicy.LegacyTileWorld : MapPresencePolicy.Native,
            IndoorSpan = raised ? new("span", Ref("cave"), 3, 9, []) : null,
        });
        _surfaces.Refs.Add(Surface("wide", Wide));
        Footprint("wide", new("wide", 0, 0), new(legacy ? MapBoundKind.LegacyExteriorV1 : MapBoundKind.SupportFloor, "tiles", null), OpenTop);
    }

    void Footprint(string id, MapPatchKey lattice, MapBoundRef lower, MapBoundRef upper, int[]? slots = null) =>
        _home.Records.Add(new MapSpaceFootprint(id, Ref("cave"), lattice, slots ?? [0], lower, upper));

    void Chain(string id, int segments) => _home.Records.Add(new MapBoundaryChain(id, MapChainKind.Authored, null,
        Enumerable.Range(0, segments + 1).Select(i => new MapChainVertex(Vertex(i), 100)).ToArray()));

    void Portal(string id, string band, int segments) => _home.Records.Add(new MapCavePortal(id, Ref("cave"), Ref("cave"),
        Enumerable.Range(0, segments + 1).Select(i => Vertex(i)).ToArray(), Ref(band), null));

    void DoorWindow(int records)
    {
        Footprint("room-floor", Home, Floor, OpenTop, Enumerable.Range(0, 128).Select(i => i / 16 * 64 + i % 16).ToArray());
        _storeys.Add(new(1, "low", "Low", null));
        _storeys.Add(new(1, "high", "High", null));
        for (int i = 0; i < 256; i++)
        {
            string id = Name("room", i), bottom = Name("bottom", i), top = Name("top", i);
            int x = i % 16, z = i % 128 / 16, low = i < 128 ? 1 : 3;
            var start = new MapLatticeVertex("floor", MapLatticeAddress.Corner(x, z));
            var end = new MapLatticeVertex("floor", MapLatticeAddress.Corner(x + 1, z));
            _home.Records.Add(Space(id, MapSpaceKind.Room, Ref("cave")));
            _home.Records.Add(new MapPrismDomain(Name("prism", i), 1, Ref(id), Ref("cave"), "", i < 128 ? "low" : "high",
                new(Unit, [new(x, z, x + 1, z + 1)], []), low, low + 1));
            AddBand(bottom, low * 100);
            AddBand(top, (low + 1) * 100);
            _home.Records.Add(new MapCavePortal(Name("door", i), Ref("cave"), Ref(id), [start, end], Ref(bottom), Ref(top)));

            void AddBand(string name, int height) => _home.Records.Add(new MapBoundaryChain(name, MapChainKind.Authored,
                null, [new(start, height), new(end, height)]));
        }
        while (_home.Records.Count < records)
            _home.Records.Add(Space(Name("unoccupied", _home.Records.Count), MapSpaceKind.Cave, Ref("cave")));
    }

    void Room(string id, MapWaterRect[] rects, MapWaterRing[] rings)
    {
        if (_storeys.Count == 0) _storeys.Add(new(1, "storey", "Storey", null));
        _home.Records.Add(Space(id, MapSpaceKind.Room, Ref("cave")));
        _home.Records.Add(new MapPrismDomain("prism-" + id, 1, Ref(id), Ref("cave"), "", "storey", new(Unit, rects, rings), 1, 2));
    }
}
