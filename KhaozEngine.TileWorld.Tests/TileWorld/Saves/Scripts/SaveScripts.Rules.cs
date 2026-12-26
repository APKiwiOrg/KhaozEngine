using System;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    // Rules of the document and its source that decide what a save finds.
    static void DocumentRules(SaveCases cases)
    {
        void Case(string name, Action<SaveCase, TileWorldDocument> script) => cases.Add($"edits/{name}", c =>
        {
            TileWorldDocument doc = Four();
            TileWorldFile.Save(doc, c.World);
            script(c, doc);
            c.Load("loaded");
        });
        void Streamed(string name, Action<SaveCase, TileWorldSource> script) => Case(name, (c, _) =>
        {
            TileWorldSource source = TileWorldSource.Open(c.World);
            source.EnsureLoaded(East);
            script(c, source);
        });
        void Mark(TileWorldDocument doc, RegionCoord coord, string name)
        {
            TileRegion region = doc.GetOrCreateRegion(coord);
            region.Markers.Add(new TileMarker { Name = name, X = coord.OriginX, Z = coord.OriginZ });
            region.Dirty = true;
        }
        void Place(TileWorldDocument doc, RegionCoord coord, long id, string shape)
        {
            TileRegion region = doc.GetRegion(coord)!;
            region.Objects.Add(new TileObject { Id = id, ArchetypeId = shape, X = coord.OriginX, Z = coord.OriginZ });
            region.Dirty = true;
        }

        Case("a marker name in two regions, the first one added again", (c, doc) =>
        {
            Mark(doc, East, "both");
            doc.RemoveRegion(Home);
            Mark(doc, Home, "both");
            c.Save("both", doc);
            c.Try("removed", () => doc.RemoveMarker("both"));
            c.Save("removed", doc);
        });
        Case("an object id in two regions", (c, doc) =>
        {
            Place(doc, Home, 7000, "crate");
            Place(doc, East, 7000, "beam");
            doc.RebuildObjectIndex();
            c.Try("removed", () => doc.RemoveObject(7000));
            c.Save("removed", doc);
        });
        Case("an object id twice in a region", (c, doc) =>
        {
            Place(doc, Home, 7000, "crate");
            Place(doc, Home, 7000, "beam");
            doc.RebuildObjectIndex();
            c.Try("removed", () => doc.RemoveObject(7000));
            c.Save("removed", doc);
        });
        Streamed("a marker name of a region that was unloaded", (c, source) =>
        {
            source.EnsureLoaded(Home);
            source.Document.SetMarker("gate", 1, 1, 0);
            c.Save("set", source.Document);
            source.Unload(Home);
            c.Try("set elsewhere", () => source.Document.SetMarker("gate", 65, 1, 0));
            c.Save("set elsewhere", source.Document);
        });
        Streamed("a marker name of a region that was deleted", (c, source) =>
        {
            source.Document.DeleteRegion(Home);
            c.Try("set elsewhere", () => source.Document.SetMarker("marker 0 0 0", 65, 1, 0));
            c.Save("set elsewhere", source.Document);
        });
        Streamed("a region that is loaded a second time", (c, source) =>
        {
            source.Document.SetUnderlay(64, 0, 0, 5);
            c.Save("changed", source.Document);
            source.Unload(East);
            c.Try("loaded again", () => source.EnsureLoaded(East));
            c.Try("changed again", () => source.Document.SetUnderlay(65, 0, 0, 5));
            c.Save("changed again", source.Document);
        });
        cases.Add("edits/how far a plane is lifted", c =>
        {
            foreach (float lift in (float[])[2.125f, 2.135f, -2.125f, 3f, -3f, 400f])
            {
                var doc = new TileWorldDocument { Id = "lift", PlaneCount = 3, PlaneHeight = lift };
                doc.GetOrCreateRegion(Home);
                doc.SetCornerHeightCm(1, 0, 0, 32700);
                doc.SetCornerHeightCm(2, 0, 0, -32700);
                doc.SetCornerHeightCm(3, 0, 1, 7);
                doc.SetCornerHeightCm(3, 0, 2, 7);
                c.Save(FormattableString.Invariant($"by {lift}"), doc);
            }
        });
        Case("a write that fails on a missing plane", (c, doc) =>
        {
            doc.PlaneCount = 3;
            c.Try("failed", () => doc.SetUnderlay(0, 0, 2, 1));
            doc.PlaneCount = 2;
            c.Save("saved", doc);
        });
        cases.Add("edits/a write that fails on a missing plane, by hand", c =>
        {
            WriteWorld(c, Home, 1, """{ "rx": 0, "rz": 0, "planes": [null], "objects": [], "markers": [] }"""u8.ToArray());
            TileWorldDocument doc = TileWorldFile.Load(c.World);
            doc.PlaneCount = 2;
            c.Try("failed", () => doc.SetUnderlay(0, 0, 1, 1));
            doc.PlaneCount = 1;
            c.Save("saved", doc);
            c.Load("loaded");
        });
    }
}
