using System;
using System.IO;
using System.Linq;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    // What a save owes to the files and folders themselves, whatever stands in them.
    static void FileRules(SaveCases cases)
    {
        void Case(string name, Action<SaveCase> script) => cases.Add($"saving/{name}", script);
        void Folder(string name, string folder) => Case(name, c =>
        {
            TileWorldDocument doc = Four();
            c.Save("first", doc, folder: folder);
            doc.SetUnderlay(0, 0, 0, 5);
            c.Save("changed", doc, folder: folder);
            c.Load("loaded", folder);
        });

        Folder("a folder with letters of other languages", "w\u00f6rld \u4e16\u754c");
        Folder("a path above 260 characters", string.Join('/', Enumerable.Repeat(new string('d', 60), 5)));
        Case("folders where a temporary name could be", c =>
        {
            TileWorldDocument doc = Four();
            Directory.CreateDirectory(c.RegionFile(0, 0) + ".tmp");
            Directory.CreateDirectory(c.Manifest() + ".tmp");
            c.Save("saved", doc);
            c.Load("loaded");
        });
        Case("files with a second name", c =>
        {
            TileWorldDocument doc = Four();
            c.SetUp(doc);
            SaveObstacle.SecondName(c.RegionFile(0, 0), c.Folder("region"));
            SaveObstacle.SecondName(c.Manifest(), c.Folder("manifest"));
            doc.SetUnderlay(0, 0, 0, 5);
            c.Save("saved", doc);
            c.Answer("the old region", c.Described(c.Folder("region")));
            c.Answer("the old manifest", c.Described(c.Folder("manifest")));
        });
        if (OperatingSystem.IsWindows()) cases.CannotAnswer("saving/rights of a new file");
        else Case("rights of a new file", Rights);
        if (OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess) cases.CannotAnswer("saving/a folder that is a link");
        else Case("a folder that is a link", c =>
        {
            TileWorldDocument doc = Four();
            Directory.CreateDirectory(c.Folder("target"));
            Directory.CreateSymbolicLink(c.World, c.Folder("target"));
            c.Save("first", doc);
            doc.SetUnderlay(0, 0, 0, 5);
            doc.DeleteRegion(North);
            c.Save("changed", doc);
            c.Load("loaded from the target", "target");
            c.Answer("the folder", new DirectoryInfo(c.World).LinkTarget is null ? "no link" : "still a link");
        });
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    static void Rights(SaveCase c)
    {
        File.WriteAllText(c.Folder("usual"), "");
        UnixFileMode usual = File.GetUnixFileMode(c.Folder("usual"));
        const UnixFileMode ownerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        UnixFileMode own = usual == ownerReadWrite ? UnixFileMode.UserRead : ownerReadWrite;
        TileWorldDocument doc = Four();
        c.SetUp(doc);
        foreach (string path in (string[])[c.RegionFile(0, 0), c.RegionFile(1, 0), c.Manifest()]) File.SetUnixFileMode(path, own);
        doc.SetUnderlay(0, 0, 0, 5);
        doc.GetOrCreateRegion(new RegionCoord(5, 5));
        c.Save("saved", doc);
        void Look(string what, string path) => c.Answer(what, File.GetUnixFileMode(path) is var mode && mode == usual ? "the usual rights" : mode == own ? "only for the owner" : $"{mode}");
        Look("a region that was written", c.RegionFile(0, 0));
        UnixFileMode untouched = File.GetUnixFileMode(c.RegionFile(1, 0));
        c.Answer("a region that was left alone", untouched == own ? "only for the owner" : untouched == usual ? "the usual rights" : $"{untouched}");
        Look("a region that is new", c.RegionFile(5, 5));
        Look("the manifest", c.Manifest());
    }
}
