using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    static void Base(SaveCases cases, string format1)
    {
        void Case(string name, Action<SaveCase> script) => cases.Add($"base/{name}", script);

        Case("small", c =>
        {
            c.Save("saved", SaveWorlds.Small());
            c.Load("loaded");
            c.SavePrefab("prefab", SaveWorlds.SmallPrefab());
        });
        Case("generated", c =>
        {
            TileWorldDocument doc = SaveWorlds.Generated(1, 3, new(0, 0), new(1, 0), new(-1, -1), new(-3, 2), new(0, -2));
            c.Save("saved", doc);
            c.Save("nothing changed", doc);
            c.Load("loaded");
        });
        Case("empty", c =>
        {
            c.Save("defaults", new TileWorldDocument());
            c.Load("without an id");
            c.Save("with an id", new TileWorldDocument { Id = "empty" });
            c.Load("loaded");
        });
        Case("empty region", c =>
        {
            var doc = new TileWorldDocument { Id = "bare", PlaneCount = 1 };
            doc.GetOrCreateRegion(new RegionCoord(2, 3));
            c.Save("saved", doc);
            c.Load("loaded");
        });
        Case("far ends", FarEnds);
        Case("last region with an object", c =>
        {
            var doc = new TileWorldDocument { Id = "far", PlaneCount = 1 };
            doc.GetOrCreateRegion(new RegionCoord(33554431, 0));
            c.Try("add", () => doc.AddObject("crate", int.MaxValue, 0, 0, 0));
            c.Save("saved", doc, refusal: new(new RegionCoord(33554431, 0)));
        });
        Case("any world", c => AnyWorld(c, SaveWorlds.Generated(2, 2, new(0, 0), new(1, 0), new(0, 1))));
        Case("format1/first region", c => FirstFormatRegion(c, format1));
        Case("written by hand and unloaded", UnloadedByHand);
        FirstFormatCases(cases, format1);
    }

    static void FarEnds(SaveCase c)
    {
        var doc = new TileWorldDocument { Id = "far", PlaneCount = 1 };
        // Tiles have 32 bits, so region 33554431 ends one past the last tile and only an empty one can be saved.
        foreach (RegionCoord coord in (RegionCoord[])[new(33554430, 33554430), new(-33554432, -33554432), new(33554431, 0), new(0, 33554431), new(int.MaxValue, int.MinValue), new(int.MinValue, int.MaxValue)])
        {
            TileRegion region = doc.GetOrCreateRegion(coord);
            region.Plane(0).Settings = [.. Enumerable.Range(0, TileRegion.TileCount).Select(i => (byte)(i == 4095 ? 1 : 0))];
        }
        doc.AddObject("crate", 2147483583, 2147483583, 0, 3);
        doc.AddObject("crate", int.MinValue, int.MinValue, 0, 1);
        doc.SetMarker("last", 2147483583, 2147483520, 0);
        doc.SetMarker("first", int.MinValue, int.MinValue, 0);
        c.Save("saved", doc);
        c.Load("loaded");
        doc.SetUnderlay(int.MinValue, int.MinValue, 0, 9);
        c.Save("one corner changed", doc);
        c.Load("loaded again");
    }

    static void FirstFormatRegion(SaveCase c, string format1)
    {
        WriteWorld(c, new RegionCoord(-1, 0), 3, File.ReadAllBytes(Path.Combine(format1, "regions", "r_-1_0.json")));
        TileWorldDocument doc = TileWorldFile.Load(c.World);
        c.Save("nothing changed, a marker has no name", doc, refusal: new(West));
        foreach (TileMarker marker in doc.AllMarkers()) marker.Name ??= "named";
        c.Save("named, not marked", doc);
        c.Save("all", doc, force: true);
        c.Load("loaded");
    }

    // Unloading takes the hash of the region in memory. A file that this engine did not write can have other bytes.
    static void UnloadedByHand(SaveCase c)
    {
        WriteWorld(c, Home, 1, Encoding.UTF8.GetBytes("""{ "rx": 0, "rz": 0, "planes": [null], "objects": [], "markers": [] }"""));
        TileWorldSource source = TileWorldSource.Open(c.World);
        source.EnsureLoaded(Home);
        source.Unload(Home);
        c.Save("saved", source.Document);
        c.Load("what a load says");
    }

    static void WriteWorld(SaveCase c, RegionCoord coord, int planes, byte[] region)
    {
        Directory.CreateDirectory(c.Folder("world/regions"));
        File.WriteAllBytes(c.RegionFile(coord.Rx, coord.Rz), region);
        File.WriteAllText(c.Manifest(), $$"""
            {"formatVersion":1,"id":"raw","planeCount":{{planes}},"regions":[{"rx":{{coord.Rx}},"rz":{{coord.Rz}},"hash":"{{TileWorldHash.OfRegionBytes(region)}}"}]}
            """);
    }

    // Every manifest and region of the format's own cases, opened where it opens, and then saved.
    static void FirstFormatCases(SaveCases cases, string format1)
    {
        using JsonDocument file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(format1, "cases.json")));
        foreach (JsonElement row in file.RootElement.EnumerateArray())
        {
            JsonElement one = row.Clone();
            if (!one.TryGetProperty("step", out JsonElement step) || one.TryGetProperty("catalog", out _) || one.TryGetProperty("identity", out _)) continue;
            bool hasRegion = one.TryGetProperty("region", out JsonElement manifest);
            int formatStep = step.GetInt32();
            cases.Add($"base/format1/{formatStep}", c =>
            {
                byte[] content = one.TryGetProperty("json", out JsonElement json) ? Encoding.UTF8.GetBytes(json.GetString()!)
                    : one.TryGetProperty("fileHex", out JsonElement hex) ? Convert.FromHexString(hex.GetString()!)
                    : File.ReadAllBytes(Path.Combine(format1, one.GetProperty("file").GetString()!));
                Directory.CreateDirectory(c.World);
                File.WriteAllBytes(c.Manifest(), hasRegion ? Encoding.UTF8.GetBytes(manifest.GetRawText()) : content);
                if (hasRegion)
                {
                    JsonElement named = manifest.GetProperty("regions")[0];
                    string path = c.RegionFile(Coordinate(named, "rx"), Coordinate(named, "rz"));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, content);
                }
                OpenAndSave(c, formatStep == 5001 ? new(West) : null);
            });
        }
    }

    static int Coordinate(JsonElement row, string name) => row.TryGetProperty(name, out JsonElement value) ? value.GetInt32() : 0;

    static void OpenAndSave(SaveCase c, WriteLocation? refusal)
    {
        var options = new TileWorldLoadOptions();
        options.RegisterMigration(-1, manifest => manifest);
        options.RegisterMigration(0, manifest => manifest);
        TileWorldSource source;
        try { source = TileWorldSource.Open(c.World, options); }
        catch (Exception thrown)
        {
            c.Answer("opened", Reason(thrown));
            return;
        }
        c.Save("nothing loaded", source.Document, folder: "elsewhere");
        try { foreach (RegionCoord coord in source.KnownRegions.ToArray()) source.EnsureLoaded(coord); }
        catch (Exception thrown)
        {
            c.Answer("loaded", Reason(thrown));
            return;
        }
        c.Save("nothing changed", source.Document, refusal: refusal);
        c.Save("all", source.Document, force: true, refusal: refusal);
    }

    static string Reason(Exception thrown) => $"refused {(thrown as TileWorldException)?.Reason?.ToString() ?? thrown.GetType().Name}";

    /// <summary>What every world has to go through, whoever made it.</summary>
    public static void AnyWorld(SaveCase c, TileWorldDocument made)
    {
        c.SetUp(made);
        AnyWorld(c);
    }

    /// <summary>The same for the world that lies in the case's folder.</summary>
    public static void AnyWorld(SaveCase c)
    {
        TileWorldDocument doc = TileWorldFile.Load(c.World);
        c.Save("nothing changed since the load", doc);
        c.Save("all", doc, force: true);
        c.Save("nothing changed", doc);
        RegionCoord[] regions = [.. doc.Regions.Keys.OrderBy(coord => coord.Rz).ThenBy(coord => coord.Rx)];
        if (regions.Length == 0) return;
        RegionCoord home = regions[regions.Length / 2];
        int x = home.OriginX + 17, z = home.OriginZ + 23, top = doc.PlaneCount - 1;
        void Edit(string step, Action edit)
        {
            c.Try(step, edit);
            c.Save(step, doc);
        }
        Edit("height", () => doc.SetCornerHeightCm(x, z, 0, 123));
        Edit("height above", () => doc.SetCornerHeightCm(x, z, top, 456));
        Edit("underlay", () => doc.SetUnderlay(x, z, 0, 77));
        Edit("overlay", () => doc.SetOverlay(x, z, top, 78));
        Edit("shape", () => doc.SetOverlayShape(x, z, 0, TileOverlayShape.CornerQuarter));
        Edit("rotation", () => doc.SetOverlayRotation(x, z, 0, 3));
        Edit("settings", () => doc.SetSettings(x, z, 0, TileSettings.Indoors));
        TileObject placed = null!;
        Edit("object added", () => placed = doc.AddObject("judge", x, z, 0, 2, ["seen"]));
        Edit("object moved", () => doc.MoveObject(placed.Id, x + 1, z, top));
        RegionCoord other = regions[^1];
        Edit("object moved far", () => doc.MoveObject(placed.Id, other.OriginX, other.OriginZ, 0));
        Edit("object turned", () =>
        {
            placed.Rotation = 1;
            doc.GetRegion(other)!.Dirty = true;
        });
        Edit("object removed", () => doc.RemoveObject(placed.Id));
        if (doc.AllObjects().OrderBy(o => o.Id).FirstOrDefault() is { } first)
        {
            Edit("first object removed", () => doc.RemoveObject(first.Id));
            Edit("first object back", () => doc.AddObject(first.ArchetypeId, first.X, first.Z, first.Plane, first.Rotation, first.Tags));
        }
        Edit("marker set", () => doc.SetMarker("judge", x, z, 0, ["seen"]));
        Edit("marker moved far", () => doc.SetMarker("judge", other.OriginX, other.OriginZ, top));
        Edit("marker removed", () => doc.RemoveMarker("judge"));
        var made = new RegionCoord(regions.Max(coord => coord.Rx) + 1, home.Rz);
        Edit("region created", () => doc.GetOrCreateRegion(made));
        Edit("region deleted", () => doc.DeleteRegion(made));
        Edit("foliage set", () => doc.SetFoliageLayer(SaveWorlds.Foliage("judge")));
        Edit("foliage removed", () => doc.RemoveFoliageLayer("judge"));
        Edit("clearance set", () => doc.SetClearance(SaveWorlds.Clearance()));
        Edit("name changed", () => doc.DisplayName += " (judged)");
        c.Load("loaded");

        TileWorldSource source = TileWorldSource.Open(c.World);
        foreach (RegionCoord coord in regions.Where((_, i) => i % 2 == 0)) source.EnsureLoaded(coord);
        c.Save("half loaded", source.Document);
        c.Save("half loaded, all", source.Document, force: true);
        c.Try("half loaded, edited", () => source.Document.SetUnderlay(regions[0].OriginX, regions[0].OriginZ, 0, 79));
        c.Save("half loaded, edited", source.Document);
        c.Try("unloaded", () => source.Unload(regions[0]));
        c.Save("unloaded", source.Document);
        c.Load("loaded at the end");
    }
}
