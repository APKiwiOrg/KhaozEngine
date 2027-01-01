using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class MapPlacementCellTraceTests
{
    internal readonly record struct Slice(float From, float To)
    {
        internal string Text => FormattableString.Invariant($"{From},{To}");
        internal MapSceneScope Scope => MapScenesWindow.Full with
        {
            Surfaces = MapScenesWindow.Full.Surfaces with { LocalMin = new(From, -4), LocalMax = new(To, 4) },
            DrawBounds = new(From, -64, -4, To, 32, 4),
        };
    }

    /// <summary>Maps in which a building calls the placement "door" a roof. The building stands beside it, far away in the
    /// same region or in the next one, which begins at 1024 m, and each window sees it or not.</summary>
    internal static IEnumerable<(string Name, MapDocument Doc, Slice[] Windows)> RoofMaps(string root)
    {
        var union = MapDocumentFile.Load(Path.Combine(root, "placement-cell-roof-union.json"));
        MapPrefabInstance building = union.Prefabs!.Instances.Single();
        yield return Map("alone", [Door(1020), Tree(1021)], [Building(1010)], [new(1015, 1023)]);
        yield return Map("border", [Door(1020), Tree(1021), Tree(1026)], [Building(1100)], [new(1015, 1030)]);
        yield return Map("inside", [Door(1020), Tree(1021), Tree(1026)], [Building(1029)], [new(1015, 1034)]);
        yield return Map("single", [Door(1020), Tree(1021)], [Building(1100)], [new(1015, 1030)]);
        yield return Map("lost", [Door(1010), Tree(1011), Door(1012, "second")], [Building(900)], [new(1005, 1015), new(895, 1015)]);
        yield return Map("across", [Door(1023.98f), Tree(1021), Tree(1026)], [Building(1100)], [new(1015, 1030)]);
        yield return Map("removed", [Door(1010), Tree(1011)], [Building(900) with { Removed = true }], [new(1005, 1015)]);
        yield return Map("gone", [Tree(1011)], [Building(900), Building(1010, "old", "door") with { Removed = true }], [new(1005, 1015), new(895, 1015)]);
        yield return Map("nowhere", [Tree(1011)], [Building(900)], [new(1005, 1015), new(895, 1015)]);
        // The map, its own building and a distant one name the same object.
        var thrice = Map("thrice", [Tree(1011)], [Building(900), Building(1010, "home", "door")], [new(1005, 1015), new(895, 1015)]);
        yield return Named(thrice, MapPrefabReferenceScope.World);
        yield return Named(Map("scope", [Door(1010)], [Building(900)], [new(1005, 1015)]), MapPrefabReferenceScope.Local);
        yield return Linked(Map("linked", [Door(1010), Tree(1011)], [Building(900)], [new(1005, 1015), new(895, 1015)]), "leaf", 14, 17);
        // The hall hides the door. The first window holds the hall alone, the second one the door too.
        yield return Linked(Map("later", [Door(1010), Tree(1011)], [Building(1100)], [new(895, 901), new(895, 1015)]), "door", 14);

        static MapPlacement Door(float x, string id = "door") => new() { Id = id, Kind = "door", AssetId = "ordinary-tree", X = x, Y = 1, Z = .5f };
        static MapPlacement Tree(float x) => new() { Id = FormattableString.Invariant($"tree-{x}"), Kind = "prop", AssetId = "tree", X = x, Y = 1, Z = .5f };
        static (string, MapDocument Doc, Slice[]) Named((string, MapDocument Doc, Slice[]) map, MapPrefabReferenceScope scope)
        {
            map.Doc.BuildingIntent = new(1, [], [], [], []) { Roofs = [new(scope, MapPrefabChildKind.Placement, "door")] };
            return map;
        }
        // As after a building is unpacked, its link stands in the map. The group has a hall on each side of the first window.
        static (string, MapDocument, Slice[]) Linked((string, MapDocument Doc, Slice[]) map, string roof, params int[] halls)
        {
            map.Doc.BuildingIntent = FarRoomFixtures.Add(map.Doc, roof, halls);
            return map with { Doc = MapDocumentFile.LoadText(MapDocumentFile.SaveText(map.Doc)) };
        }
        MapPrefabInstance Building(float x, string id = "distant", string leaf = "leaf") => building with
        {
            Id = id,
            Transform = building.Transform with { Position = new(x, 0, .5f) },
            Bindings = new([building.Bindings.Entries.Single() with { WorldId = leaf }]),
        };
        (string, MapDocument, Slice[]) Map(string name, MapPlacement[] placements, MapPrefabInstance[] buildings, Slice[] windows)
        {
            using var fixture = NativeSceneFixtures.Create("empty");
            var doc = fixture.Document;
            doc.NativeAssets = union.NativeAssets;
            doc.BuildingIntent = null;
            long number = 0;
            foreach (var placement in placements) { placement.NumericId = ++number; doc.Placements.Add(placement); }
            doc.Prefabs = new(1, 1, buildings.Select(b => b with
            { Bindings = new([b.Bindings.Entries.Single() with { NumericId = ++number, Removed = false }]) }).ToArray(), []);
            doc.NumericIdHighWaterMark = number;
            return ("roof-" + name, MapDocumentFile.LoadText(MapDocumentFile.SaveText(doc)), windows);
        }
    }

    /// <summary>The native side reads the same maps from their files.</summary>
    static void Pin(string name, MapDocument doc)
    {
        string file = "placement-cell-" + name + ".json", text = MapDocumentFile.SaveText(doc);
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, file), text);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", file)), text);
    }
}
