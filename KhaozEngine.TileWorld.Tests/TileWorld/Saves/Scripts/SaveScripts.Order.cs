using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    // What decides the order in a file: the manifest goes by Rz and then Rx, whatever happened to the regions before.
    static void Order(SaveCases cases, string format1)
    {
        void Case(string name, Action<SaveCase> script) => cases.Add($"order/{name}", script);

        Case("a region removed and added again", c =>
        {
            TileWorldDocument doc = Four();
            c.Save("first", doc);
            doc.RemoveRegion(Home);
            doc.SetUnderlay(doc.GetOrCreateRegion(Home).Coord.OriginX, 0, 0, 1);
            c.Save("removed and added", doc);
            doc.DeleteRegion(West);
            c.Save("another deleted", doc);
            doc.SetUnderlay(doc.GetOrCreateRegion(West).Coord.OriginX, 0, 0, 1);
            c.Save("and added", doc);
            c.Save("all", doc, force: true);
            c.Load("loaded");
        });
        Case("regions in another order", c =>
        {
            var there = new TileWorldDocument { Id = "order", PlaneCount = 1 };
            var back = new TileWorldDocument { Id = "order", PlaneCount = 1 };
            RegionCoord[] coords = [new(0, 0), new(1, 0), new(-1, 0), new(0, -1), new(10, -1), new(2, 5), new(-2, 5), new(9, 0)];
            foreach (RegionCoord coord in coords) there.GetOrCreateRegion(coord);
            foreach (RegionCoord coord in coords.Reverse()) back.GetOrCreateRegion(coord);
            c.Save("there", there);
            c.Save("back", back, folder: "back");
        });
        Case("objects and markers", c =>
        {
            TileWorldDocument doc = Crowded();
            TileRegion region = doc.GetRegion(Home)!;
            c.Save("as added", doc);
            Reorder(region.Objects, rows => rows.Reverse());
            Reorder(region.Markers, rows => rows.Reverse());
            region.Dirty = true;
            c.Save("the other way round", doc);
            Reorder(region.Objects, rows => rows.OrderBy(o => o.Id % 7).ThenByDescending(o => o.Id));
            Reorder(region.Markers, rows => rows.OrderBy(m => m.Name.Length));
            region.Dirty = true;
            c.Save("shuffled", doc);
        });
        Case("the same id on the same tile", c =>
        {
            TileWorldDocument doc = new() { Id = "twins", PlaneCount = 1 };
            TileRegion region = doc.GetOrCreateRegion(Home);
            foreach (string shape in (string[])["b", "a", "c"]) region.Objects.Add(new TileObject { Id = 5, ArchetypeId = shape, X = 1, Z = 1 });
            foreach (string tag in (string[])["b", "a", "c"]) region.Markers.Add(new TileMarker { Name = "twin", X = 1, Z = 1, Tags = [tag] });
            c.Save("as added", doc);
            Reorder(region.Objects, rows => rows.Reverse());
            Reorder(region.Markers, rows => rows.Reverse());
            region.Dirty = true;
            c.Save("the other way round", doc);
            c.Load("loaded");
        });
        Case("one marker name in several regions", c =>
        {
            TileWorldDocument doc = Four();
            foreach (RegionCoord coord in (RegionCoord[])[North, Home, West, East])
                doc.GetRegion(coord)!.Markers.Add(new TileMarker { Name = "everywhere", X = coord.OriginX, Z = coord.OriginZ });
            c.Save("the last by Rz and Rx wins", doc);
            doc.DeleteRegion(North);
            c.Save("then the next", doc);
            c.Load("loaded");
        });
    }

    static TileWorldDocument Crowded()
    {
        var doc = new TileWorldDocument { Id = "crowded", PlaneCount = 3 };
        doc.GetOrCreateRegion(Home);
        var dice = new SaveDice(6);
        for (int i = 0; i < 40; i++) doc.AddObject(SaveWorlds.Shapes[i % 6], dice.Next(3), dice.Next(3), dice.Next(3), i);
        // The order goes by UTF-16 units: capitals first, and an emoji before the last letters that need no pair.
        foreach (string name in (string[])["b", "B", "a", "\u00e9", "Z", "aa", "a b", "a-b", "a_b", "10", "9", "\uff21", "\ud83d\ude00", "\ue000"]) doc.SetMarker(name, 1, 1, dice.Next(2));
        return doc;
    }

    static void Reorder<T>(IList<T> rows, Func<IEnumerable<T>, IEnumerable<T>> order)
    {
        T[] next = [.. order(rows.ToArray())];
        rows.Clear();
        foreach (T row in next) rows.Add(row);
    }
}
