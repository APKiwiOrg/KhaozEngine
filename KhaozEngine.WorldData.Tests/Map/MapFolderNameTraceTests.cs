using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Markers;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Prefabs;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;
using Kind = KhaozEngine.MapDoc.Prefabs.MapPrefabChildKind;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Writes small maps with good and bad names, what format 9 does with each, and what format 10 answers.</summary>
public sealed class MapFolderNameTraceTests
{
    const string TraceFile = "folder-names.tsv";
    const string Room = "prefab/a/Record/room", Ceiling = "prefab/a/Surface/ceiling", Deck = "prefab/a/Surface/deck%2Fdeck-support%2Ffloor", OwnItem = "prefab/b/Placement/item";
    static readonly MapPatchKey Ground = new("exterior", 0, 0), Indoors = new(Deck, 0, 0), Elsewhere = new("exterior", 200, 0), Sill = new("sill", 0, 0);
    static readonly MapRecordRef Outside = new("exterior", Ground), Low = new("low", Ground);

    // Format 10 answers with the names that need a row, with the one that it refuses, or that a name is there twice. A line that ends with a reason
    // is refused although format 9 saves and captures the map. Its window fails there too, except for plants.
    static IEnumerable<(string Name, string Answer, Func<MapDocument, MapAssetClosure, MapDocument> Change)> Cases()
    {
        // What a building names may be missing. Then no row says where it stands, and a window that shows it is incomplete.
        yield return Built("chain on a floor of the map", "", Edge("exterior"));
        yield return Built("chain on a floor that is missing", "", Edge("ghost"));
        yield return Built("strip between two chains of the map", "", Strip(new("high", Ground)));
        yield return Built("strip to a chain in another patch", "ref record high", Strip(new("high", Elsewhere)));
        yield return Built("strip to a room", "", Strip(Outside));
        yield return Built("strip to a chain that is missing", "", Strip(new("ghost", Ground)));
        yield return Built("strip to a chain of another building", "ref surface " + Deck, Strip(new("prefab/a/Record/door-top", Indoors)));
        yield return Built("strip to a chain of another building beside a floor of the map", "ref record prefab/a/Record/door-top", Strip(new("prefab/a/Record/door-top", Ground)));
        yield return Built("object on a floor of the map", "", Seat(On("exterior")));
        yield return Built("object on a floor of another building", "ref surface " + Ceiling, Seat(On(Ceiling)));
        yield return Built("object on a floor that is missing", "", Seat(On("ghost")));
        yield return Built("object in a room of the map", "ref record exterior", Seat(In("exterior")));
        yield return Built("object in a room that is a chain", "ref record low", Seat(In("low")));
        yield return Built("object in a room that is missing", "", Seat(In("ghost")));
        yield return Built("marker on a floor that is missing", "", Entry(On("ghost")));
        yield return Built("light of an object in the place of its own", "ref placement post", Lamp("post"));
        yield return Built("light of an object that is missing", "no placement ghost", Lamp("ghost"));
        yield return Built("light of a missing object, taken away again", "", new MapPrefabRemoveOverride(new(Kind.Light, "lamp"), Lamp("ghost")));
        yield return Built("water in a medium that is missing", "", Pool("ghost", Outside));
        yield return Built("water under a room that is missing", "", Pool("brine", new("ghost", Ground)));
        yield return Built("water under a room of another building beside a floor of the map", "ref record " + Room, Pool("brine", new(Room, Ground)));
        yield return Built("water under a room of another building beside a floor that is missing", "ref record " + Room, Pool("brine", new(Room, new("ghost", 0, 0))));
        yield return Built("water under a room of another building beside another floor of it", "ref surface " + Ceiling, Pool("brine", new(Room, new(Ceiling, 0, 0))));
        yield return Built("roof over a room of another building", "ref record " + Room, Roof(Room));
        yield return Built("roof over a room that is missing", "", Roof("ghost"));
        yield return Around("in another patch", "a", new("exterior", Elsewhere));
        yield return Around("that is a chain", "a", Low);
        yield return Around("that is missing", "a", new("ghost", Ground));
        yield return Around("on a floor that is missing", "a", new("exterior", new("ghost", 0, 0)));
        yield return Around("that is missing and that no child needs", "b", new("ghost", Ground));

        yield return Object("on a floor of the map", "", On("exterior"));
        yield return Object("on a floor of a building", "no surface " + Ceiling, On(Ceiling));
        yield return Object("on a floor that is missing", "no surface ghost", On("ghost"));
        yield return Object("in a room of a building", "ref record " + Room, In(Room));
        yield return Object("in a room that is a chain", "ref record low", In("low"));
        yield return Object("in a room that is missing", "no record ghost", In("ghost")); // A name that nothing has is a fault of the map.
        yield return Sign("on a floor of a building", "ref surface " + Ceiling, On(Ceiling));
        yield return Sign("on a floor that is missing", "no surface ghost", On("ghost")); // The same.
        yield return Sign("in a room of a building", "ref record " + Room, In(Room));
        yield return Sign("in a room that is a chain", "ref record low", In("low"));
        yield return Sign("in a room that is missing", "no record ghost", In("ghost")); // The same.
        yield return Bulb("of an object of a building", "", OwnItem);
        yield return Bulb("of an object that is missing", "no placement ghost", "ghost");
        const string roof = "prefab/b/Placement/roof";
        yield return Link("over a room of a building", "ref record " + Room, roof, Room);
        yield return Link("over a room that is a chain", "ref record low", roof, "low");
        yield return Link("of an object that is missing", "no placement ghost", "ghost", Room); // The same.
        yield return Link("over a room that is missing", "no record ghost", roof, "ghost"); // The same.
        yield return Link("with a group that is missing", "no roofGroup ghost", roof, Room, "ghost"); // The same.
        yield return Own("roof group with a room that is missing", "no record ghost", d => // The same.
            Intent(d, groups: [new("group", [World(Kind.Record, "ghost")])]));
        yield return Own("storey of a building that is missing", "no instance ghost", d =>
            Intent(d, storeys: [new(1, "attic", "Attic", "ghost")]));
        yield return Pond("under a room of the map", "", "brine", Outside);
        yield return Pond("under a room in another patch", "ref record exterior", "brine", new("exterior", Elsewhere));
        yield return Pond("under a chain", "", "brine", Low);
        yield return Pond("under a room of a building", "ref surface " + Deck, "brine", new(Room, Indoors));
        yield return Pond("under a room of a building beside a floor of the map", "ref record " + Room, "brine", new(Room, Ground));
        yield return Pond("under a room of a building beside another floor of it", "ref surface " + Ceiling, "brine", new(Room, new(Ceiling, 0, 0)));
        // The chain of this building stands on the floor of the map, and that patch says nothing about the building.
        yield return ("water under a chain of a building beside the floor of the map on which it stands", "ref record prefab/c/Record/edge", (document, assets) =>
        {
            document.NumericIdHighWaterMark = 200;
            document = Place(document, assets, new MapPlacePrefab("c", "canopy", new(new(8, 0, -12), 0, 1))
            { ParentSpace = Outside, InitialOverrides = [PrefabFixtures.MarkerNames(assets.GetPrefab("canopy"), "c").Single(), OwnFloor, Edge("exterior")] });
            document.Water!.Bodies.Add(Water("pond", "brine", new("prefab/c/Record/edge", Ground), -9));
            return document;
        });
        yield return Pond("under a room that is missing", "no record ghost", "brine", new("ghost", Ground)); // The same.
        yield return Pond("in a medium that is missing", "no medium ghost", "ghost", Outside);
        foreach (bool mask in new[] { true, false })
        {
            // A mask of a floor in the settings stands where its shape stands.
            var owner = mask ? World(Kind.Surface, "exterior") : World(Kind.Placement, OwnItem);
            yield return Moss("fine", "", mask, owner, On("exterior"));
            yield return Moss("owned by an object that is missing", "no placement ghost", mask, World(Kind.Placement, "ghost"), On("exterior")); // The same, and the window of format 9 works.
            yield return Moss("on a floor that is missing", "no surface ghost", mask, owner, On("ghost"));
            yield return Moss("in a room that is missing", "no record ghost", mask, owner, In("ghost")); // The same, and the window of format 9 works.
        }

        // A building that stands may not hand over what it binds. What it has handed over lives in a row of its own or not at all.
        const string line = "prefab/a/Record/door-top", item = "prefab/a/Placement/item";
        yield return Handed("floor that the building binds", "twice", "a", Kind.Surface, Ceiling, false, Edge(Ceiling));
        yield return Handed("chain that the building binds", "twice", "a", Kind.Record, line, false, Strip(new(line, Indoors)));
        yield return Handed("object that the building binds", "twice", "a", Kind.Placement, item, false, Lamp(item));
        yield return Handed("floor with a row of its own", "ref surface porch", "a", Kind.Surface, "porch", false, Edge("porch"));
        yield return Handed("chain with a row of its own", "ref record eaves", "a", Kind.Record, "eaves", false, Strip(new("eaves", Elsewhere)));
        yield return Handed("object with a row of its own", "ref placement rack", "a", Kind.Placement, "rack", false, Lamp("rack"));
        yield return Handed("floor that is gone", "", "a", Kind.Surface, "porch", true, Edge("porch"));
        yield return Handed("chain that is gone", "", "a", Kind.Record, "eaves", true, Strip(new("eaves", Ground)));
        yield return Handed("object that is gone", "no placement rack", "a", Kind.Placement, "rack", true, Lamp("rack"));
        yield return Handed("object of a building that is missing", "ref placement rack", "ghost", Kind.Placement, "rack", false, Lamp("rack"));
        yield return Left("light that the building has taken away", "twice", removed: false, unpacked: false, taken: true);
        yield return Left("light of a building that is removed", "twice", removed: true, unpacked: false, taken: false);
        yield return Left("light of an unpacked building", "", removed: true, unpacked: true, taken: false);
        yield return Left("light that an unpacked building had taken away", "twice", removed: true, unpacked: true, taken: true);
        yield return Left("light under the name of another child", "twice", removed: true, unpacked: true, taken: false, t => t with { Binding = t.Binding with { Child = new(Kind.Light, "spare") } });
        yield return Left("light that another building hands over", "twice", removed: true, unpacked: true, taken: false, t => t with { InstanceId = "a" });
        yield return Own("transfer, light that is handed over twice", "twice", d => d.Prefabs = new(1, 1, d.Prefabs!.Instances, new[] { "first", "second" }
            .Select(key => new MapPrefabBindingTransfer("a", new(new(Kind.Light, key), "spare", null, false)) { Retired = true }).ToArray()));

        yield return Records("strip between two chains", "", Wall(new("high", Ground)));
        yield return Records("strip to a chain that is missing", "no record ghost", Wall(new("ghost", Ground)));
        yield return Records("strip to a chain in another patch", "no record high", Wall(new("high", Elsewhere)));
        yield return Records("strip to a room", "no record exterior", Wall(Outside));
        yield return Records("strip to a chain of a building", "no record prefab/a/Record/door-top", Wall(new("prefab/a/Record/door-top", Indoors)));
        yield return Records("chain on a floor of a building", "no surface " + Ceiling, Line("line", Ceiling));
        yield return Records("room in a storey that is missing", "no storey ghost", Den("", "ghost"));
        yield return Records("room of a building that is missing", "no instance ghost", Den("ghost", "ground"));
        yield return Floor("that paints one of a building", "ref surface " + Deck, Deck, null);
        yield return Floor("that paints one that is missing", "no surface ghost", "ghost", null); // The same.
        // No square has a plant of this layer.
        yield return Layer("on a floor of a building", "", On(Deck));
        yield return Layer("on a floor that is missing", "no surface ghost", On("ghost"));
        yield return Layer("in a room of a building", "", In(Room));
        yield return Layer("in a room that is missing", "no record ghost", In("ghost")); // The same, and the window of format 9 works.
        yield return Floor("in a room of the map", "", null, Outside);
        yield return Floor("in a room of a building", "no record " + Room, null, new(Room, Indoors));
        yield return Floor("in a room that is missing", "no record ghost", null, new("ghost", Ground));
    }

    [Fact]
    public void What_becomes_of_a_name_that_a_row_should_not_have()
    {
        MapAssetClosure assets = PrefabFixtures.Village().Assets;
        MapDocument plain = Base(assets);
        string text = MapDocumentFile.SaveText(plain);
        var trace = new StringBuilder();
        IReadOnlyList<string> rows = Rows(plain);
        foreach (string row in rows) trace.Append(row).Append('\n');
        foreach (var (name, answer, change) in Cases())
        {
            MapDocument document = change(MapDocumentFile.LoadText(text), assets);
            document.NumericIdHighWaterMark = plain.NumericIdHighWaterMark;
            MapScenesBuilder.Seal(document);
            trace.AppendJoin('\t', ["case", name, .. FormatNine(document, assets), answer]).Append('\n');
            Changes(trace, rows, Rows(document));
        }
        MapPrefabInventoryTraceTests.Compare(TraceFile, trace.ToString());
    }

    /// <summary>Whether it saves the map and reads it again, what a scene and a window of it say, and the full resolution.</summary>
    static string[] FormatNine(MapDocument document, MapAssetClosure assets)
    {
        string Try(Func<string> act)
        {
            try { return act(); }
            catch (MapDocumentException refused) { return $"{refused.Reason}"; }
            // One of the maps names a floor that the capture looks up without a check.
            catch (KeyNotFoundException) { return "crash"; }
        }
        using var source = MapDocumentSource.FromDocument(document);
        string window = "none";
        string capture = Try(() =>
        {
            MapSceneSourceResult captured = MapSceneSource.Capture(source, assets);
            if (captured.Source is { } scene)
            {
                var scope = new MapSceneScope(new(WorldFrame.Origin, new(-12, -20), new(20, 4), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
                    new(-12, -64, -20, 20, 64, 4), MapSceneChannels.All);
                MapScopedSceneResult result = MapSceneAcquisition.Run(scene, scope);
                window = result.Witness.CompleteForScope ? "complete" : result.Status.ToString();
                result.Scene?.PreparationOwnership?.Dispose();
            }
            return captured.Status.ToString();
        });
        return
        [
            Try(() => { _ = MapDocumentFile.LoadText(MapDocumentFile.SaveText(document)); return "saved"; }), capture, window,
            Try(() => { _ = MapNativeResolution.Resolve(document, assets, PrefabFixtures.Options()); return "resolved"; }),
        ];
    }

    static IReadOnlyList<string> Rows(MapDocument document) => MapFolderRows.Of(document, -1, name => name is not ("a" or "c" or "post" or "rack" or "porch" or "indoor" or "shared-huts" or "ground"));

    // A row is known by all that stands before its text and by its name, and most changes touch a small part of it.
    static void Changes(StringBuilder trace, IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        static string Key(string row) => row[..(row.StartsWith("patch", StringComparison.Ordinal) ? row.IndexOf("\"cellMinX\"", StringComparison.Ordinal)
            : row.StartsWith("settings", StringComparison.Ordinal) ? 8 : row.IndexOf(',', StringComparison.Ordinal))];
        var known = before.Select((row, at) => (Key(row), at)).ToDictionary(r => r.Item1, r => r.at, StringComparer.Ordinal);
        foreach (string row in after)
        {
            if (!known.TryGetValue(Key(row), out int at)) { trace.Append("add\t").Append(row).Append('\n'); continue; }
            string old = before[at];
            if (old == row) continue;
            int first = old.Zip(row).TakeWhile(p => p.First == p.Second).Count();
            int last = Enumerable.Range(0, Math.Min(old.Length, row.Length) - first).TakeWhile(i => old[^(i + 1)] == row[^(i + 1)]).Count();
            trace.Append(FormattableString.Invariant($"change\t{at}\t{first}\t{old.Length - first - last}\t")).Append(row, first, row.Length - first - last).Append('\n');
        }
        Assert.All(before, row => Assert.Contains(after, r => Key(r) == Key(row)));
    }

    static MapSpaceFootprint Domain(string id, MapPatchKey slot, int firstX) => new(id, Outside, slot,
        Enumerable.Range(0, 16).SelectMany(z => Enumerable.Range(firstX, 16).Select(x => z * 64 + x)).ToArray(),
        new(MapBoundKind.SupportFloor, "exterior", null), new(MapBoundKind.OpenTop, null, null));

    // The building "a" and the post are in the square (0, -1), the building "b" and everything that a case adds in the one to its
    // west. The room of "a" lies on both sides of the border.
    static MapDocument Base(MapAssetClosure assets)
    {
        MapDocument document = MapDocumentFile.LoadText(PrefabFixtures.FormatSixJson(false));
        document.Id = "names";
        document.TileSize = MapFolderRows.Square;
        document.Bounds = new() { MinX = -64, MinZ = -64, MaxX = 64, MaxZ = 0 };
        document.PlayableBounds = document.Bounds;
        document.NativeAssets = assets.Roots.ToList();
        document.NumericIdHighWaterMark = 100;
        document.Prefabs = new(1, 1, [], []);
        Intent(document);
        document.Water = new();
        document.Water.Media.Add(new("brine", MapWaterMediumKind.Water, 1));
        document.Foliage = Plants([], []);
        document.Placements.Add(new() { Id = "post", Kind = "post", AssetId = "lantern", X = 12, Y = 0, Z = -12, Scale = 1 });
        var patch = PrefabFixtures.Patch("exterior", 16, 16, -200);
        patch.Records.Add(new MapSpaceDoc("exterior", MapSpaceKind.Exterior, null, null, [], [], [], []));
        patch.Records.Add(Domain("exterior-domain", Ground, 0));
        patch.Records.Add(Line("low", "exterior"));
        patch.Records.Add(Line("high", "exterior", 100));
        document.Surfaces.Patches.Add(Ground, patch);
        var west = PrefabFixtures.Patch("exterior", 16, 16, -200);
        (west.Key, west.CellMinX) = (new("exterior", -1, 0), 48);
        west.Records.Add(Domain("exterior-west", west.Key, 48));
        document.Surfaces.Patches.Add(west.Key, west);
        document.Surfaces.Refs.Add(PrefabFixtures.Surface("exterior", MapSurfaceRole.SupportFloor));
        MapScenesBuilder.Seal(document);
        document = Place(document, assets, new MapPlacePrefab("a", "hut", new(new(1, 0, -4), MathF.PI, 1)) { ParentSpace = Outside });
        document = Place(document, assets, new MapPlacePrefab("b", "canopy", new(new(-6, 0, -8), 0, 1)) { ParentSpace = Outside });
        // The numbers of a building that a case places again end below this mark.
        document.NumericIdHighWaterMark = 300;
        return document;
    }

    // The group belongs to the roof of the hut, whose file names it.
    static void Intent(MapDocument document, MapRoofLinkDoc[]? links = null, MapRoofGroupDoc[]? groups = null, MapLocalLightDoc[]? lights = null,
        MapLocalMarkerDoc[]? markers = null, MapStoreyDoc[]? storeys = null) => document.BuildingIntent =
        new(1, links ?? [], [.. groups ?? [], new("shared-huts", [])], lights ?? [], markers ?? [])
        { Storeys = [.. storeys ?? [], new(1, "ground", "Ground", null)] };

    static MapDocument Place(MapDocument document, MapAssetClosure assets, MapPlacePrefab building) => MapPrefabEdits.Prepare(document, assets, building).After;

    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Own(string name, string answer, Action<MapDocument> change) =>
        (name, answer, (document, _) => { change(document); return document; });

    // A change that adds a child is placed with a good name first, because the editor gives out the names of the children.
    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Built(string name, string answer, MapPrefabOverride change) => ("building, " + name, answer, (document, assets) =>
    {
        MapPrefabOverride good = change.Child.Kind switch
        {
            Kind.Record when change.Child.Key == "strip" => Strip(new("high", Ground)),
            Kind.Record => Edge("exterior"),
            Kind.Placement => Seat(On("exterior")),
            Kind.WaterBody => Pool("brine", Outside),
            Kind.RoofLink => Roof(Room),
            _ => change,
        };
        MapPrefabOverride[] With(MapPrefabOverride last) => change.Child.Kind == Kind.Record ? [OwnFloor, last] : [last];
        bool adds = change is MapPrefabAddOverride;
        document.Prefabs = new(1, 1, document.Prefabs!.Instances.Where(i => i.Id != "b").ToArray(), []);
        document.NumericIdHighWaterMark = 200;
        document = Place(document, assets, new MapPlacePrefab("b", "canopy", new(new(-6, 0, -8), 0, 1)) { ParentSpace = Outside, InitialOverrides = adds ? With(good) : [] });
        // A child that a change takes away keeps its name as a removed one.
        return Change(document, "b", b => b with
        {
            Overrides = With(change),
            Bindings = new(b.Bindings.Entries.Select(e => e with { Removed = change is MapPrefabRemoveOverride && e.Child == change.Child }).ToArray()),
        });
    });

    // The square holds more transfers than buildings.
    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Handed(string name, string answer, string from, Kind kind, string id, bool gone, MapPrefabOverride user) =>
        ("transfer, " + name, answer, (document, assets) =>
        {
            document = Built("", "", user).Item3(document, assets);
            if (!gone && id == "porch")
            {
                var patch = PrefabFixtures.Patch(id, 1, 1, 0);
                document.Surfaces.Patches.Add(patch.Key, patch);
                document.Surfaces.Refs.Add(PrefabFixtures.Surface(id, MapSurfaceRole.SupportFloor));
                document.NativeResourceTransforms = [new(kind, id, new(10, 0, -20, 0, 1), new string('a', 64))];
            }
            else if (!gone && id == "eaves") document.Surfaces.Patches[Ground].Records.Add(Line(id, "exterior"));
            else if (!gone && id == "rack") document.Placements.Add(new() { Id = id, Kind = "post", AssetId = "lantern", X = 10, Y = 0, Z = -20, Scale = 1 });
            MapPrefabBindingTransfer Transfer(Kind of, string key, string world, bool retired) => new(from, new(new(of, key), world, null, false)) { Retired = retired };
            document.Prefabs = new(1, 1, document.Prefabs!.Instances,
                [Transfer(Kind.Light, "spare", "spare", true), Transfer(kind, "handed", id, gone)]);
            return document;
        });

    // A building that leaves hands over only its lamp.
    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Left(string name, string answer, bool removed, bool unpacked, bool taken,
        Func<MapPrefabBindingTransfer, MapPrefabBindingTransfer>? change = null) =>
        ("transfer, " + name, answer, (document, _) =>
        {
            var lamp = new MapPrefabChildKey(Kind.Light, "lamp");
            document = Change(document, "b", b => b with
            {
                Removed = removed,
                Unpacked = unpacked,
                Overrides = taken ? [.. b.Overrides, new MapPrefabRemoveOverride(lamp, null)] : b.Overrides,
                Bindings = new(b.Bindings.Entries.Select(e => e with { Removed = e.Child == lamp ? taken : unpacked }).ToArray()),
            });
            var handed = new MapPrefabBindingTransfer("b", document.Prefabs!.Instances.Single(i => i.Id == "b").Bindings.Entries.Single(e => e.Child == lamp)) { Retired = true };
            document.Prefabs = new(1, 1, document.Prefabs.Instances, [change?.Invoke(handed) ?? handed]);
            return document;
        });

    static MapDocument Change(MapDocument document, string building, Func<MapPrefabInstance, MapPrefabInstance> change)
    {
        document.Prefabs = new(1, 1, document.Prefabs!.Instances.Select(i => i.Id == building ? change(i) : i).ToArray(), []);
        return document;
    }

    // The floor of the building itself on which its records are anchored.
    static MapPrefabOverride OwnFloor => Added(PrefabFixtures.SurfaceChild(Sill.SurfaceId, MapSurfaceRole.SupportFloor, PrefabFixtures.Patch(Sill.SurfaceId, 1, 1, 0)));

    static MapPrefabOverride Edge(string surface) => Added(new MapPrefabRecordChild(new(Kind.Record, "edge"), Line("edge", surface), Sill)
    {
        References = PrefabFixtures.Slots(PrefabFixtures.Anchor(Sill.SurfaceId), PrefabFixtures.Surf("/value/vertices/0/vertex/surfaceId", surface, MapPrefabReferenceScope.World),
            PrefabFixtures.Surf("/value/vertices/1/vertex/surfaceId", surface, MapPrefabReferenceScope.World)),
    });

    static MapPrefabOverride Strip(MapRecordRef upper) => Added(new MapPrefabRecordChild(new(Kind.Record, "strip"), new MapWallStrip("strip", Low, upper, MapStripFacing.Front, 1), Sill)
    {
        References = PrefabFixtures.Slots(PrefabFixtures.Anchor(Sill.SurfaceId), PrefabFixtures.Ref("/value/lowerChain", Low.Id, Low.Anchor.SurfaceId, MapPrefabReferenceScope.World),
            PrefabFixtures.Ref("/value/upperChain", upper.Id, upper.Anchor.SurfaceId, MapPrefabReferenceScope.World)),
    });

    static MapPrefabOverride Seat(MapSupportBinding support) => Added(new MapPrefabPlacementChild(new(Kind.Placement, "seat"),
        new() { Id = "seat", Kind = "item", AssetId = "item", X = 8, Z = 2, Scale = 1, SupportBinding = support })
    {
        References = PrefabFixtures.Slots(support.SurfaceId is { } floor ? PrefabFixtures.Surf("/value/supportBinding/surfaceId", floor, MapPrefabReferenceScope.World)
            : PrefabFixtures.Slot("/value/supportBinding/spaceId", Kind.Record, support.SpaceId!, MapPrefabReferenceScope.World)),
    });

    static MapPrefabOverride Entry(MapSupportBinding support) => new MapPrefabReplaceOverride(new(Kind.Marker, "entry"), new MapPrefabMarkerChild(new(Kind.Marker, "entry"),
        new(2, "entry", "Gate", new(8, 0, 2), 0, "entrance", true, []) { HeightMode = MapMarkerHeightMode.Support, SupportBinding = support })
    { References = PrefabFixtures.Slots(PrefabFixtures.Surf("/value/supportBinding/surfaceId", support.SurfaceId!, MapPrefabReferenceScope.World)) });

    static MapPrefabOverride Lamp(string owner) => new MapPrefabReplaceOverride(new(Kind.Light, "lamp"),
        new MapPrefabLightChild(new(Kind.Light, "lamp"), new(1, "lamp", World(Kind.Placement, owner), new(0, 1, 0), Vector3.One, 1, 4, false)));

    static MapPrefabOverride Pool(string medium, MapRecordRef cover) => Added(new MapPrefabWaterChild(new(Kind.WaterBody, "basin"), Water("basin", medium, cover))
    {
        References = PrefabFixtures.Slots(new MapPrefabReferenceSlot("/value/medium", World(Kind.WaterMedium, medium)),
            PrefabFixtures.Ref("/value/covers/0", cover.Id, cover.Anchor.SurfaceId, MapPrefabReferenceScope.World)),
    });

    static MapPrefabOverride Roof(string room) => Added(new MapPrefabRoofChild(new(Kind.RoofLink, "cover"),
        new("cover", new(MapPrefabReferenceScope.Local, Kind.Placement, "roof"), [World(Kind.Record, room)], [], 3)));

    static MapPrefabOverride Added(MapPrefabChild child) => new MapPrefabAddOverride(child.Key, child);

    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Around(string name, string building, MapRecordRef parent) =>
        ("building in a room " + name, "", (document, _) => Change(document, building, b => b with { ParentSpace = parent }));

    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Object(string name, string answer, MapSupportBinding support) => Own("object " + name, answer, d =>
        d.Placements.Add(new() { Id = "thing", Kind = "item", AssetId = "item", X = -1, Z = -2, Scale = 1, SupportBinding = support }));

    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Sign(string name, string answer, MapSupportBinding support) => Own("marker " + name, answer, d =>
        Intent(d, markers: [new(2, "sign", "Sign", new(-1, 0, -2), 0, "landmark", true, []) { HeightMode = MapMarkerHeightMode.Support, SupportBinding = support }]));

    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Bulb(string name, string answer, string owner) => Own("light " + name, answer, d =>
        Intent(d, lights: [new(1, "bulb", World(Kind.Placement, owner), new(0, 1, 0), Vector3.One, 1, 4, false)]));

    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Link(string name, string answer, string roof, string room, params string[] groups) => Own("roof link " + name, answer, d =>
        Intent(d, links: [new("link", World(Kind.Placement, roof), [World(Kind.Record, room)], groups.Select(g => World(Kind.RoofGroup, g)).ToArray(), 3)]));

    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Pond(string name, string answer, string medium, MapRecordRef cover) => Own("water " + name, answer, d =>
        d.Water!.Bodies.Add(Water("pond", medium, cover, -9)));

    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Moss(string name, string answer, bool mask, MapPrefabReference owner, MapSupportBinding support) =>
        Own((mask ? "plant mask " : "plant owner ") + name, answer, d => d.Foliage = mask
            ? Plants([new("mask", owner, support, MapFoliageClearanceKind.Solid, new MapFoliageRect(-9, -9, -8, -8))], []) : Plants([], [new(owner, support)]));

    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Records(string name, string answer, params MapTopologyRecord[] records) =>
        Own("ground, " + name, answer, d => d.Surfaces.Patches[Ground].Records.AddRange(records));

    // A floor in a room has a row in a square, and any other one stands in the settings.
    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Floor(string name, string answer, string? paints, MapRecordRef? room) => Own("floor " + name, answer, d =>
    {
        d.Surfaces.Refs.Add(PrefabFixtures.Surface(room is null ? "paint" : "indoor", paints is null ? MapSurfaceRole.SupportFloor : MapSurfaceRole.PaintOverride) with
        { PaintTargetSurfaceId = paints, IndoorSpan = room is null ? null : new("span", room, 0, 300, []) });
        if (paints is null) return;
        var patch = PrefabFixtures.Patch("paint", 1, 1, 0);
        (patch.Key, patch.CellMinX) = (new("paint", -1, 0), 63);
        d.Surfaces.Patches.Add(patch.Key, patch);
    });

    static (string, string, Func<MapDocument, MapAssetClosure, MapDocument>) Layer(string name, string answer, MapSupportBinding support) => Own("plant layer " + name, answer, d =>
        d.Foliage = Plants([], [], support));

    static MapBoundaryChain Line(string id, string surface, int height = -200) => new(id, MapChainKind.Authored, null,
        [new(new(surface, MapLatticeAddress.Corner(0, 0)), height), new(new(surface, MapLatticeAddress.Corner(1, 0)), height)]);

    static MapTopologyRecord Wall(MapRecordRef upper) => new MapWallStrip("wall", Low, upper, MapStripFacing.Front, 1);

    static MapTopologyRecord[] Den(string building, string storey) =>
    [
        new MapSpaceDoc("den", MapSpaceKind.Room, Outside, null, [], [], [], []),
        new MapPrismDomain("den-domain", 1, new("den", Ground), Outside, building, storey, new(MapLatticeFrame.ImportedMetreCentimetre, [new MapWaterRect(8, 8, 10, 10)], []), 0, 3),
    ];

    static MapWaterBodyDoc Water(string id, string medium, MapRecordRef cover, long x = 8) =>
        new(id, 0, medium, "pool-material", new(MapLatticeFrame.ImportedMetreCentimetre, [new(x, 2, x + 1, 3)], []), [cover]);

    static MapFoliageSet Plants(MapFoliageMask[] masks, MapFoliageOwnerSupport[] owners, MapSupportBinding? support = null) => new(1, [new(1, "moss", support ?? On("exterior"), 8, -16, .25f, 32, 32, MapRowDirection.PositiveZ, 23, .5f, .8f, 1.4f, -.01f, [new("item", 1)], [1],
        [new(1, "material", MapFoliageMaterialKind.Ordinary)], new("legacy-tile", 1, 0), true, false, 0, 0, [], [], masks, owners, [])]);

    static MapSupportBinding On(string floor) => new(MapSupportBindingKind.Surface, floor, null, null, null, null);

    static MapSupportBinding In(string room) => new(MapSupportBindingKind.Space, null, room, 0, 4, 4);

    static MapPrefabReference World(MapPrefabChildKind kind, string id) => new(MapPrefabReferenceScope.World, kind, id);
}
