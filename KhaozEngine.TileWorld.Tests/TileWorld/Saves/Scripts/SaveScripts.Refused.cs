using System;
using System.IO;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    // A world that no load would take. Nothing may be written, neither into a new folder nor over the last save.
    static void Refused(SaveCases cases, string format1)
    {
        void Case(string name, Action<TileWorldDocument> spoil, Action<TileWorldDocument>? repair = null, WriteLocation? refusal = null) => cases.Add($"refused/{name}", c =>
        {
            TileWorldDocument doc = Four();
            c.SetUp(doc);
            doc.SetUnderlay(0, 0, 0, 5);
            c.Try("spoiled", () => spoil(doc));
            c.Save("over the last save", doc, refusal: refusal);
            c.Save("over the last save, all", doc, force: true, refusal: refusal);
            c.Save("into a new folder", doc, folder: "new", refusal: refusal);
            c.Load("still loads");
            if (repair is null) return;
            repair(doc);
            c.Save("repaired", doc);
            c.Load("loaded");
        });

        Case("more planes than the regions", doc => doc.PlaneCount = 3, doc => doc.PlaneCount = 2);
        Case("fewer planes than the regions", doc => doc.PlaneCount = 1, doc => doc.PlaneCount = 2);
        Case("no plane", doc => doc.PlaneCount = 0);
        Case("object beside its region", doc => doc.GetRegion(East)!.Objects[0].X = 63, doc => doc.GetRegion(East)!.Objects[0].X = 64);
        Case("object north of its region", doc => doc.GetRegion(Home)!.Objects[0].Z = 64);
        Case("object below the ground", doc => doc.GetRegion(Home)!.Objects[0].Plane = -1);
        Case("object above the last plane", doc => doc.GetRegion(North)!.Objects[0].Plane = 2, doc => doc.GetRegion(North)!.Objects[0].Plane = 1);
        Case("marker beside its region", doc => doc.GetRegion(West)!.Markers[0].X = 0, doc => doc.GetRegion(West)!.Markers[0].X = -1);
        Case("marker north of its region", doc => doc.GetRegion(West)!.Markers[0].Z = 64, doc => doc.GetRegion(West)!.Markers[0].Z = 63);
        Case("marker south of its region", doc => doc.GetRegion(North)!.Markers[0].Z = 63);
        Case("marker below the ground", doc => doc.GetRegion(West)!.Markers[0].Plane = -1);
        Case("marker above the last plane", doc => doc.GetRegion(West)!.Markers[0].Plane = int.MaxValue);
        Case("foliage above the last plane", doc =>
        {
            foreach (RegionCoord coord in (RegionCoord[])[Home, East, West, North]) doc.DeleteRegion(coord);
            doc.SetFoliageLayer(SaveWorlds.Foliage("high", 1));
            doc.PlaneCount = 1;
        }, doc => doc.RemoveFoliageLayer("high"));
        Case("several faults, foliage first", doc =>
        {
            doc.SetFoliageLayer(SaveWorlds.Foliage("high", 1));
            doc.PlaneCount = 1;
            doc.GetRegion(Home)!.Objects[0].X = 64;
        });
        Case("several faults, the first region added", doc =>
        {
            doc.GetRegion(West)!.Objects[0].X = 64;
            doc.GetRegion(East)!.Markers[0].X = 0;
            doc.GetRegion(North)!.Objects[0].Plane = 9;
        });
        Case("several faults in a region, objects first", doc =>
        {
            doc.GetRegion(Home)!.Markers[0].X = 64;
            doc.GetRegion(Home)!.Objects[1].Plane = 9;
            (doc.GetRegion(Home)!.Objects[1].X, doc.GetRegion(Home)!.Objects[2].X) = (99, 77);
        });
        Case("an object that is null", doc => doc.GetRegion(Home)!.Objects.Add(null!), doc => doc.GetRegion(Home)!.Objects.Remove(null!), new(Home, "objects[6]"));
        Case("a marker that is null", doc => doc.GetRegion(Home)!.Markers.Add(null!), doc => doc.GetRegion(Home)!.Markers.Remove(null!), new(Home, "markers[2]"));
        cases.Add("refused/a plane that is null", c =>
        {
            TileWorldDocument doc = Four();
            c.SetUp(doc);
            TileRegion region = doc.GetRegion(Home)!;
            c.Try("assign plane", () => region.Planes[1] = null!);
            region.Dirty = true;
            c.Save("saved", doc);
        });
        cases.Add("refused/arguments", c =>
        {
            TileWorldDocument doc = Four();
            c.Save("no world", null!);
            c.Watch("no folder", "world", () => TileWorldFile.Save(doc, null!));
            c.Watch("an empty folder name", "world", () => TileWorldFile.Save(doc, ""));
            c.Watch("a blank folder name", "world", () => TileWorldFile.Save(doc, " \t"));
            File.WriteAllText(c.World, "a file");
            c.Save("a file where the folder has to go", doc);
        });
    }
}
