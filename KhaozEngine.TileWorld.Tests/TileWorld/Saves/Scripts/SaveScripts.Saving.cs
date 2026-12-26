using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    static readonly RegionCoord Home = new(0, 0), East = new(1, 0), West = new(-1, 0), North = new(0, 1);

    static TileWorldDocument Four(ulong seed = 4) => SaveWorlds.Generated(seed, 2, Home, East, West, North);

    static void Saving(SaveCases cases, string format1)
    {
        void Case(string name, Action<SaveCase> script) => cases.Add($"saving/{name}", script);

        Case("only what changed", c =>
        {
            TileWorldDocument doc = Four();
            c.Save("first", doc);
            c.Save("nothing changed", doc);
            doc.SetUnderlay(64, 0, 0, 5);
            c.Save("one region", doc);
            doc.MoveObject(doc.GetRegion(Home)!.Objects[0].Id, -1, 0, 0);
            c.Save("two regions", doc);
            c.Save("all", doc, force: true);
            c.Load("loaded");
        });
        Case("another folder", c =>
        {
            TileWorldDocument doc = Four();
            c.Save("first", doc);
            c.Save("into an empty folder", doc, folder: "second");
            doc.SetUnderlay(0, 0, 0, 5);
            c.Save("changed into the second", doc, folder: "second");
            c.Save("then into the first", doc);
            c.Load("the first is behind");
            c.Save("all into the first", doc, force: true);
            c.Load("loaded");
        });
        Case("over another world", c =>
        {
            c.SetUp(SaveWorlds.Generated(5, 2, Home, East, new(7, 7)), "clean");
            c.SetUp(SaveWorlds.Generated(5, 2, Home, East, new(7, 7)), "all");
            TileWorldDocument doc = Four();
            c.SetUp(doc);
            c.Save("clean", doc, folder: "clean");
            c.Load("the other world's regions stay", "clean");
            c.Save("all", doc, force: true, folder: "all");
            c.Load("loaded", "all");
        });
        Case("streamed", Streamed);
        Case("streamed into an empty folder", c =>
        {
            c.SetUp(Four());
            TileWorldSource source = TileWorldSource.Open(c.World);
            source.EnsureLoaded(Home);
            c.Save("saved", source.Document, folder: "second");
            c.Load("regions without a file", "second");
        });
        Case("markers of regions that stay on the disk", CarriedMarkers);
        Case("trimmed", c =>
        {
            TileWorldDocument doc = Four();
            c.Save("first", doc);
            TileRegion region = doc.GetRegion(Home)!;
            region.Plane(0).Overlay = [.. new ushort[TileRegion.TileCount]];
            region.Plane(1).Heights = [.. new short[TileRegion.TileCount]];
            region.Trim();
            c.Save("trimmed, not marked", doc);
            region.Plane(0).Overlay = [.. new ushort[TileRegion.TileCount]];
            region.Plane(0).Heights = [.. new short[TileRegion.TileCount]];
            region.Dirty = true;
            c.Save("trimmed by the save", doc);
            c.Answer("layers after the save", $"overlay {(region.Plane(0).Overlay is null ? "gone" : "there")}, ground {(region.Plane(0).Heights is null ? "gone" : "there")}, heights above {(region.Plane(1).Heights is null ? "gone" : "there")}");
            c.Load("loaded");
        });
        Case("a file that is gone", c =>
        {
            TileWorldDocument doc = Four();
            c.SetUp(doc);
            File.Delete(c.RegionFile(1, 0));
            c.Save("the region", doc);
            File.Delete(c.Manifest());
            c.Save("the manifest", doc);
            Directory.Delete(c.World, recursive: true);
            c.Save("the folder", doc);
            c.Load("loaded");
        });
        Case("a file that somebody changed", c =>
        {
            TileWorldDocument doc = Four();
            c.SetUp(doc);
            File.AppendAllText(c.RegionFile(1, 0), " ");
            c.Save("clean", doc);
            c.Load("refused");
            c.Save("all", doc, force: true);
            c.Load("loaded");
        });
        Case("other files in the folder", c =>
        {
            TileWorldDocument doc = Four();
            c.SetUp(doc);
            string regions = c.Folder("world/regions");
            foreach (string name in (string[])["notes.txt", "r_9_9.json", "r_01_2.json", "r_+1_2.json", "r_-0_2.json", "r_1_2.json.bak", "r_1_2_3.json", "r_a_b.json", "r_1.json", "R_8_8.json", "r_99999999999_0.json", "r_7_7.json.tmp", "r_0_0.json.0a1b2c.new", "r_-5_-6.json"])
                File.WriteAllText(Path.Combine(regions, name), "{}");
            Directory.CreateDirectory(Path.Combine(regions, "old"));
            File.WriteAllText(Path.Combine(regions, "old", "r_3_3.json"), "{}");
            File.WriteAllText(c.Folder("world/readme.txt"), "a world");
            File.WriteAllText(c.Folder("world/r_2_2.json"), "{}");
            File.WriteAllText(c.Folder("world/world.json.0a1b2c.pending"), "{}");
            c.Save("saved", doc);
        });
        PreviousManifests(cases);
        FileRules(cases);
        Case("a culture with other signs", c =>
        {
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NegativeSign = "~";
            culture.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo before = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = culture;
            try
            {
                TileWorldDocument doc = Four();
                c.Save("first", doc);
                doc.DeleteRegion(West);
                c.Save("one deleted", doc);
                c.Load("loaded");
            }
            finally { CultureInfo.CurrentCulture = before; }
        });
        Case("other ways to name the folder", c =>
        {
            TileWorldDocument doc = Four();
            c.Watch("with a separator at the end", "world", () => TileWorldFile.Save(doc, c.World + Path.DirectorySeparatorChar), saved: doc);
            string own = $"saves-{Guid.NewGuid():N}"; // The scratch folder can be on another drive.
            try { c.Watch("from the current folder", Path.GetFullPath(own), () => TileWorldFile.Save(doc, own), saved: doc); }
            finally { if (Directory.Exists(own)) Directory.Delete(own, recursive: true); }
            c.Save("deep", doc, folder: "not/made/yet");
        });
    }

    static void Streamed(SaveCase c)
    {
        c.SetUp(Four());
        TileWorldSource source = TileWorldSource.Open(c.World);
        TileWorldDocument doc = source.Document;
        c.Save("nothing loaded", doc);
        c.Save("nothing loaded, all", doc, force: true);
        source.EnsureLoaded(Home);
        source.EnsureLoaded(East);
        c.Save("two loaded", doc);
        doc.SetCornerHeightCm(1, 1, 0, 999);
        doc.SetMarker("new", 2, 2, 0, []);
        c.Save("one changed", doc);
        c.Try("unload a changed region", () =>
        {
            doc.SetUnderlay(64, 0, 0, 1);
            source.Unload(East);
        });
        c.Save("the change saved", doc);
        c.Try("unload", () => source.Unload(East));
        c.Try("unload through the document", () => doc.RemoveRegion(Home));
        c.Save("both unloaded", doc);
        c.Try("create over an unloaded region", () => doc.GetOrCreateRegion(Home));
        c.Try("delete an unloaded region", () => doc.DeleteRegion(West));
        c.Save("an unloaded region deleted", doc);
        c.Try("delete a loaded region", () =>
        {
            source.EnsureLoaded(North);
            doc.SetUnderlay(0, 64, 0, 1);
            doc.DeleteRegion(North);
        });
        c.Save("a loaded region deleted", doc);
        doc.GetOrCreateRegion(new RegionCoord(5, 5));
        c.Save("a region created", doc);
        c.Try("unload the new region", () => source.Unload(new RegionCoord(5, 5)));
        c.Save("the new region unloaded", doc);
        c.Load("loaded");
    }

    static void CarriedMarkers(SaveCase c)
    {
        c.SetUp(Four());
        TileWorldSource source = TileWorldSource.Open(c.World);
        TileWorldDocument doc = source.Document;
        source.EnsureLoaded(Home);
        c.Try("a name that is taken", () => doc.SetMarker("marker 1 0 0", 1, 1, 0));
        doc.GetRegion(Home)!.Markers.Add(new TileMarker { Name = "marker 1 0 0", X = 3, Z = 3, Tags = ["the loaded one wins"] });
        doc.GetRegion(Home)!.Dirty = true;
        c.Save("the same name twice", doc);
        doc.DeleteRegion(West);
        c.Save("the rows of a deleted region go", doc);
        c.Load("loaded");
    }

    // The writer reads the manifest that lies in the folder: hashes and markers of what is not loaded come from there.
    static void PreviousManifests(SaveCases cases)
    {
        void Spoiled(string name, Action<string> spoil, WriteLocation? refusal = null) => cases.Add($"saving/over a manifest/{name}", c =>
        {
            c.SetUp(Four());
            TileWorldSource source = TileWorldSource.Open(c.World);
            source.EnsureLoaded(Home);
            source.EnsureLoaded(East);
            spoil(c.Manifest());
            source.Document.SetUnderlay(0, 0, 0, 5);
            c.Save("saved", source.Document, refusal: refusal);
        });
        void Bytes(string name, Func<string, byte[]> manifest, WriteLocation? refusal = null) =>
            Spoiled(name, path => File.WriteAllBytes(path, manifest(File.ReadAllText(path))), refusal);
        void Case(string name, Func<string, string> manifest, WriteLocation? refusal = null) =>
            Bytes(name, text => Encoding.UTF8.GetBytes(manifest(text)), refusal);
        Case("cut off", text => text[..(text.Length / 2)]);
        Case("empty", _ => "");
        Case("null", _ => "null");
        Case("a list", _ => "[]");
        Case("no regions", _ => """{"formatVersion":1,"id":"x"}""");
        Case("null regions", _ => """{"formatVersion":1,"id":"x","regions":null}""");
        Case("a null region", _ => """{"formatVersion":1,"id":"x","regions":[null]}""");
        Case("null markers", text => text.Replace("\"markers\": [", "\"markers\": null, \"other\": [", StringComparison.Ordinal));
        Case("a null marker", _ => """{"formatVersion":1,"id":"x","markers":[null]}""", new(null, "markers[0]"));
        Case("a marker without a name", _ => """{"formatVersion":1,"id":"x","markers":[{"name":null,"x":-3,"z":3}]}""", new(West, "markers[0].name"));
        Case("a newer format", text => text.Replace("\"formatVersion\": 1", "\"formatVersion\": 2", StringComparison.Ordinal));
        Case("comments and commas", text => "// by hand\n" + text.Replace("\"regions\": [", "/* rows */ \"Regions\": [", StringComparison.Ordinal).TrimEnd()[..^1] + ",}");
        Case("rows twice", _ => """
            {"formatVersion":1,"id":"x","regions":[{"rx":1,"rz":0,"hash":"first"},{"rx":1,"rz":0,"hash":"SECOND"},{"rx":5,"rz":5,"hash":"gone"}],
             "markers":[{"name":"a","x":-3,"z":3,"tags":[]},{"name":"a","x":-4,"z":4,"plane":1},{"name":"b","x":3,"z":3},{"name":"c","x":900,"z":3},{"name":"A","x":3,"z":70,"tags":["kept",null]}]}
            """);
        Case("a number as text", text => text.Replace("\"planeCount\": 2", "\"planeCount\": \"2\"", StringComparison.Ordinal));
        Bytes("with a byte order mark", text => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text)]);
        Bytes("as UTF-16", text => [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(text)]);
        Bytes("as UTF-16, high byte first", text => [.. Encoding.BigEndianUnicode.Preamble, .. Encoding.BigEndianUnicode.GetBytes(text)]);
        Bytes("with a byte that is no text", text =>
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            bytes[text.IndexOf("marker -1 0 1", StringComparison.Ordinal)] = 0xFF;
            return bytes;
        });
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) cases.CannotAnswer("saving/over a manifest/that nobody may read");
        else Spoiled("that nobody may read", path => { if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.None); });
        Case("a hash that is null", _ => """{"formatVersion":1,"id":"x","regions":[{"rx":1,"rz":0,"hash":null}]}""");
    }
}
