using System;
using System.IO;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    static void Prefabs(SaveCases cases, string format1)
    {
        void Case(string name, Action<SaveCase> script) => cases.Add($"prefabs/{name}", script);

        Case("taken, turned, placed", c =>
        {
            TileWorldCatalogs catalogs = SaveWorlds.Catalogs();
            TileWorldDocument doc = SaveWorlds.Generated(8, 3, Home, East);
            c.SetUp(doc);
            TilePrefab prefab = TilePrefabs.Extract(doc, catalogs, new TileRect(50, 5, 24, 41), 0, 2, name: "yard");
            c.SavePrefab("taken", prefab);
            c.LoadPrefab("loaded");
            for (int turn = 1; turn < 4; turn++) c.SavePrefab($"turned {turn}", TilePrefabs.Rotate(prefab, turn), $"turned-{turn}.json");
            TilePrefab loaded = TilePrefabFile.Load(Path.Combine(c.Folder("prefabs"), "turned-1.json"));
            c.Try("placed", () => TilePrefabs.Place(doc, loaded, 3, 2, 1, 0));
            c.Save("placed", doc);
            c.Try("placed at the edge", () => TilePrefabs.Place(doc, prefab, 104, 23, 2, 0));
            c.Save("placed at the edge", doc);
            c.Try("placed outside", () => TilePrefabs.Place(doc, prefab, 110, 23, 0, 0));
            c.Save("placed outside", doc);
            c.Load("world loaded");
        });
        Case("only what was written", c =>
        {
            TileWorldDocument doc = SaveWorlds.Generated(8, 3, Home);
            var above = new TileWorldDocument { Id = "above", PlaneCount = 3 };
            above.SetUnderlay(above.GetOrCreateRegion(Home).Coord.OriginX + 2, 2, 1, 6);
            c.SavePrefab("no objects, no markers", TilePrefabs.Extract(doc, SaveWorlds.Catalogs(), new TileRect(0, 0, 3, 2), 1, 1, false, false));
            c.SavePrefab("no derived heights", TilePrefabs.Extract(above, SaveWorlds.Catalogs(), new TileRect(1, 1, 3, 2), 0, 3, includeDerivedHeights: false));
            c.SavePrefab("derived heights", TilePrefabs.Extract(above, SaveWorlds.Catalogs(), new TileRect(1, 1, 3, 2), 0, 3));
            c.LoadPrefab("loaded");
        });
        Case("made by hand", c =>
        {
            c.SavePrefab("empty", new TilePrefab());
            c.LoadPrefab("empty loaded");
            c.SavePrefab("null lists", new TilePrefab { Name = null!, Width = 1, Height = 1, PlaneCount = 1, Planes = [new TilePrefabPlane()], Objects = null!, Markers = null! });
            c.LoadPrefab("null lists loaded");
            c.SavePrefab("odd numbers", new TilePrefab
            {
                Name = "odd",
                Width = -1,
                Height = int.MaxValue,
                PlaneCount = 0,
                Planes = [new TilePrefabPlane { HeightsRelative = [], Underlay = [1, 65535], Overlay = [0], OverlayShape = [255], OverlayRotation = [9], Settings = [128, 0, 1] }, null],
                Objects = [new TilePrefabObject { ArchetypeId = "crate", X = -5, Z = int.MinValue, Plane = 7, Rotation = 11, SizeX = 0, SizeZ = -1, Tags = [] }],
                Markers = [new TilePrefabMarker { Name = "m", X = 3, Tags = [] }],
            });
            c.LoadPrefab("odd numbers loaded");
            c.SavePrefab("null planes", new TilePrefab { Planes = null! }, "null.json");
            c.SavePrefab("no prefab", null!, "null.json");
            c.SavePrefab("a folder below", new TilePrefab { Name = "deep" }, "a/b/deep.json");
            c.SavePrefab("null rows", new TilePrefab { Name = "nulls", Width = 1, Height = 1, PlaneCount = 1, Planes = [null], Objects = [null!], Markers = [null!] });
            c.LoadPrefab("null rows loaded");
        });
        Case("letters of other languages", c => c.SavePrefab("saved", new TilePrefab { Name = "house" }, "h\u00e4user \u4e16\u754c/\u5bb6.json"));
        Case("a file name and no folder", c =>
        {
            string name = $"saves-{Guid.NewGuid():N}.json";
            try
            {
                var prefab = new TilePrefab { Name = "bare" };
                c.Watch("saved", Directory.GetCurrentDirectory(), () => TilePrefabFile.Save(prefab, name),
                    saved: prefab, fileToWatch: Path.GetFullPath(name));
                c.Answer("in the current folder", File.Exists(name) ? c.Described(name) : "no file");
            }
            finally { File.Delete(name); }
        });
        Case("stopped", c =>
        {
            TilePrefab prefab = new() { Name = "first", Width = 1, Height = 1, PlaneCount = 1, Planes = [null] };
            c.SavePrefab("first", prefab);
            prefab.Name = "second";
            SaveObstacle.Folder(c.Folder("prefabs/prefab.json"));
            c.SavePrefab("a folder where the file has to go", prefab);
            Directory.Delete(c.Folder("prefabs/prefab.json"));
            c.SavePrefab("after it is gone", prefab);
            prefab.Name = "third";
            SaveObstacle.Folder(c.Folder("prefabs/prefab.json.tmp"));
            c.SavePrefab("a folder where the first copy has to go", prefab);
            c.LoadPrefab("loaded");
        });
    }
}
