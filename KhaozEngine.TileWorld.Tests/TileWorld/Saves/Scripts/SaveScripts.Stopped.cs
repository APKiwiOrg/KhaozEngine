using System;
using System.IO;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    // A save that something stops: what is on the disk, what a load of it says, and what the next save makes of it.
    static void Stopped(SaveCases cases, string format1)
    {
        void Case(string name, Action<SaveCase> script) => cases.Add($"stopped/{name}", script);

        foreach (RegionCoord? at in (RegionCoord?[])[Home, East, West, North, null])
        {
            string file = at is { } region ? $"region {region.Rx} {region.Rz}" : "the manifest";
            string Way(SaveCase c) => at is { } coord ? c.RegionFile(coord.Rx, coord.Rz) : c.Manifest();
            Case($"first save at {file}", c =>
            {
                Directory.CreateDirectory(c.Folder("world/regions"));
                SaveObstacle.Folder(Way(c));
                StopAndGoOn(c, Four(), () => Directory.Delete(Way(c)));
            });
            Case($"later save at {file}", c =>
            {
                TileWorldDocument doc = Four();
                TileWorldFile.Save(doc, c.World);
                foreach (RegionCoord coord in (RegionCoord[])[Home, East, West, North]) doc.SetUnderlay(coord.OriginX, coord.OriginZ, 0, 5);
                SaveObstacle.Folder(Way(c));
                StopAndGoOn(c, doc, () => Directory.Delete(Way(c)));
            });
        }
        Case("at a new region between two old ones", c =>
        {
            TileWorldFile.Save(SaveWorlds.Generated(4, 2, Home, North), c.World);
            TileWorldDocument doc = TileWorldFile.Load(c.World);
            doc.SetUnderlay(0, 0, 0, 5);
            doc.GetOrCreateRegion(East);
            SaveObstacle.Folder(c.RegionFile(1, 0));
            StopAndGoOn(c, doc, () => Directory.Delete(c.RegionFile(1, 0)));
        });
        // What was deleted goes after the regions, so a stop at a region leaves its file.
        Case("at a region, with another one deleted", c =>
        {
            TileWorldDocument doc = Four();
            TileWorldFile.Save(doc, c.World);
            doc.SetUnderlay(0, 0, 0, 5);
            doc.SetUnderlay(64, 0, 0, 5);
            doc.DeleteRegion(North);
            SaveObstacle.Folder(c.RegionFile(1, 0));
            StopAndGoOn(c, doc, () => Directory.Delete(c.RegionFile(1, 0)));
        });
        // Regions are written in the order the document holds them, which only a stopped save shows.
        Case("behind a region that was removed and added again", c =>
        {
            TileWorldDocument doc = Four();
            TileWorldFile.Save(doc, c.World);
            doc.RemoveRegion(Home);
            doc.GetOrCreateRegion(Home);
            doc.SetUnderlay(64, 0, 0, 5);
            SaveObstacle.Folder(c.RegionFile(1, 0));
            StopAndGoOn(c, doc, () => Directory.Delete(c.RegionFile(1, 0)));
        });
        // The manifest is text of the header, and a number it cannot hold stops the save after the regions and the deletes.
        Case("by a number the manifest cannot hold", c =>
        {
            TileWorldDocument doc = Four();
            TileWorldFile.Save(doc, c.World);
            doc.SetUnderlay(0, 0, 0, 5);
            doc.DeleteRegion(North);
            doc.PlaneHeight = float.NaN;
            StopAndGoOn(c, doc, () => doc.PlaneHeight = 3f);
        });
        Case("by a marker without a name", c =>
        {
            TileWorldDocument doc = Four();
            TileWorldFile.Save(doc, c.World);
            doc.DeleteRegion(North);
            doc.GetRegion(Home)!.Markers.Add(new TileMarker { Name = null! });
            doc.GetRegion(Home)!.Dirty = true;
            StopAndGoOn(c, doc, () => doc.GetRegion(Home)!.Markers.RemoveAt(2));
        });

        void Closed(string name, bool possible, Action<TileWorldDocument> edit, Func<SaveCase, IDisposable> close)
        {
            if (!possible)
            {
                cases.CannotAnswer($"stopped/{name}");
                return;
            }
            Case(name, c =>
            {
                TileWorldDocument doc = Four();
                TileWorldFile.Save(doc, c.World);
                edit(doc);
                c.Save("stopped", doc, blocked: () => close(c));
                c.Load("what a load says");
                c.Save("the next save", doc);
                c.Load("loaded");
            });
        }
        void Change(TileWorldDocument doc)
        {
            doc.SetUnderlay(0, 0, 0, 5);
            doc.SetUnderlay(-1, 0, 0, 5);
        }
        Closed("no file beside the regions can be written", SaveObstacle.CanCloseFolders, Change, c => SaveObstacle.CloseFolder(c.Folder("world/regions")));
        Closed("the old manifest cannot be replaced", SaveObstacle.CanCloseFolders, doc =>
        {
            Change(doc);
            doc.DeleteRegion(East);
        }, c => SaveObstacle.CloseFolder(c.World));
        Closed("a file that cannot be deleted", SaveObstacle.CanCloseFolders, doc => doc.DeleteRegion(East), c => SaveObstacle.CloseFolder(c.Folder("world/regions")));
        Closed("a file that cannot be deleted after two were written", SaveObstacle.CanLockFiles, doc =>
        {
            Change(doc);
            doc.DeleteRegion(East);
        }, c => SaveObstacle.LockFile(c.RegionFile(1, 0)));
        Closed("the second region cannot be replaced", SaveObstacle.CanLockFiles, Change, c => SaveObstacle.LockFile(c.RegionFile(-1, 0)));
    }

    static void StopAndGoOn(SaveCase c, TileWorldDocument doc, Action clear)
    {
        c.Save("stopped", doc);
        c.Load("what a load says");
        clear();
        c.Save("the next save", doc);
        c.Load("loaded");
    }
}
