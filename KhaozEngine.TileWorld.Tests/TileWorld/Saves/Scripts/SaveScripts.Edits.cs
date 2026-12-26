using System;
using System.Linq;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    // One kind of edit after another, each followed by a save that rewrites only what changed.
    static void Edits(SaveCases cases, string format1)
    {
        void Case(string name, Action<SaveCase, TileWorldDocument, Action<string, Action>> script) => cases.Add($"edits/{name}", c =>
        {
            TileWorldDocument doc = SaveWorlds.Generated(3, 2, new(0, 0), new(1, 0), new(-1, 0));
            TileWorldFile.Save(doc, c.World);
            script(c, doc, (step, edit) =>
            {
                c.Try(step, edit);
                c.Save(step, doc);
            });
            c.Load("loaded");
        });

        Case("tiles", (_, doc, edit) =>
        {
            edit("height", () => doc.SetCornerHeightCm(5, 6, 0, -77));
            edit("height above", () => doc.SetCornerHeightCm(5, 6, 1, 501));
            edit("height tried", () => doc.TrySetCornerHeightCm(-1, 0, 0, 12));
            edit("height tried outside", () => doc.TrySetCornerHeightCm(900, 0, 0, 12));
            edit("height outside", () => doc.SetCornerHeightCm(900, 0, 0, 12));
            edit("underlay", () => doc.SetUnderlay(64, 0, 0, 40000));
            edit("overlay", () => doc.SetOverlay(64, 63, 0, 2));
            edit("shape", () => doc.SetOverlayShape(64, 63, 1, TileOverlayShape.CornerThreeQuarter));
            edit("rotation", () => doc.SetOverlayRotation(-64, 0, 1, -1));
            edit("settings", () => doc.SetSettings(-64, 63, 0, TileSettings.Bridge | TileSettings.FeatherOverlay));
            edit("the same value again", () => doc.SetUnderlay(64, 0, 0, 40000));
            edit("underlay outside", () => doc.SetUnderlay(-900, 0, 0, 1));
            edit("plane outside", () => doc.SetUnderlay(0, 0, 2, 1));
        });
        Case("derived heights", (_, doc, edit) =>
        {
            TileRegion fresh = null!;
            edit("fresh region", () => fresh = doc.GetOrCreateRegion(new RegionCoord(0, 1)));
            edit("ground", () => doc.SetCornerHeightCm(3, 70, 0, 90));
            edit("first corner above", () => doc.SetCornerHeightCm(4, 70, 1, 90));
            edit("filled again", () => doc.FillDerivedHeights(fresh, 1));
            edit("filled on the ground", () => doc.FillDerivedHeights(fresh, 0));
            edit("back to derived", () =>
            {
                fresh.Plane(1).Heights = null;
                fresh.Dirty = true;
            });
        });
        Case("layers in place", (_, doc, edit) =>
        {
            TileRegion region = doc.GetRegion(new RegionCoord(0, 0))!;
            edit("one value, not marked", () => region.Plane(0).Underlay![7] = 60000);
            edit("marked", () => region.Dirty = true);
            edit("replaced", () =>
            {
                region.Plane(1).Settings = [.. Enumerable.Range(0, TileRegion.TileCount).Select(i => (byte)i)];
                region.Dirty = true;
            });
            edit("taken away", () =>
            {
                region.Plane(0).Heights = null;
                region.Plane(0).Underlay = null;
                region.Dirty = true;
            });
            edit("changed and marked clean", () =>
            {
                doc.SetUnderlay(1, 1, 0, 3);
                region.Dirty = false;
            });
            edit("marked again", () => region.Dirty = true);
        });
        Case("objects", (_, doc, edit) =>
        {
            TileObject crate = null!;
            edit("added", () => crate = doc.AddObject("crate", 10, 11, 0, 0));
            edit("added with tags", () => doc.AddObject("hall", 12, 11, 1, 7, ["b", "a", "b"]));
            edit("added with no tags", () => doc.AddObject("hall", 12, 12, 1, -1, []));
            edit("moved", () => doc.MoveObject(crate.Id, 11, 11, 1));
            edit("moved to another region", () => doc.MoveObject(crate.Id, 70, 11, 0));
            edit("moved nowhere", () => doc.MoveObject(crate.Id, 900, 900, 0));
            edit("removed", () => doc.RemoveObject(crate.Id));
            edit("removed twice", () => doc.RemoveObject(crate.Id));
            edit("added after a removal", () => doc.AddObject("crate", 10, 11, 0, 0));
            edit("added nowhere", () => doc.AddObject("crate", 900, 11, 0, 0));
            edit("id taken and not used", () => doc.AllocateObjectId());
        });
        Case("object fields", (_, doc, edit) =>
        {
            TileRegion region = doc.GetRegion(new RegionCoord(0, 0))!;
            TileObject o = region.Objects[0];
            edit("not marked", () => o.ArchetypeId = "changed");
            edit("marked", () => region.Dirty = true);
            void Field(string step, Action set) => edit(step, () =>
            {
                set();
                region.Dirty = true;
            });
            Field("id", () => o.Id = 5000);
            Field("place", () => (o.X, o.Z, o.Plane) = (63, 0, 1));
            Field("rotation", () => o.Rotation = -5);
            Field("tags", () => o.Tags = ["one", "two"]);
            Field("one more tag", () => o.Tags!.Add("three"));
            Field("tag changed", () => o.Tags![0] = "first");
            Field("no tag left", () => o.Tags!.Clear());
            Field("tags gone", () => o.Tags = null);
            edit("index rebuilt", doc.RebuildObjectIndex);
            edit("removed by its new id", () => doc.RemoveObject(5000));
        });
        Case("object rows", (_, doc, edit) =>
        {
            TileRegion region = doc.GetRegion(new RegionCoord(0, 0))!;
            void Rows(string step, Action set) => edit(step, () =>
            {
                set();
                region.Dirty = true;
            });
            Rows("added", () => region.Objects.Add(new TileObject { Id = 9001, ArchetypeId = "beam", X = 1, Z = 2, Rotation = 9, Tags = ["row"] }));
            Rows("inserted", () => region.Objects.Insert(0, new TileObject { Id = 9000, ArchetypeId = "beam", X = 1, Z = 2 }));
            Rows("removed", () => region.Objects.Remove(region.Objects[2]));
            Rows("removed at", () => region.Objects.RemoveAt(0));
            Rows("replaced", () => region.Objects[0] = new TileObject { Id = 9002, ArchetypeId = "wall", X = 3, Z = 3, Plane = 1 });
            Rows("cleared", () => region.Objects.Clear());
        });
        Case("markers", (_, doc, edit) =>
        {
            TileMarker gate = null!;
            TileRegion region = doc.GetRegion(new RegionCoord(0, 0))!;
            edit("set", () => gate = doc.SetMarker("gate", 1, 2, 0));
            edit("set with tags", () => doc.SetMarker("well", 1, 2, 1, ["water", "deep"]));
            edit("set with no tags", () => doc.SetMarker("tree", 2, 2, 1, []));
            edit("moved", () => gate = doc.SetMarker("gate", 3, 2, 0, ["open"]));
            edit("moved to another region", () => gate = doc.SetMarker("gate", -3, 2, 0));
            edit("moved nowhere", () => doc.SetMarker("gate", 900, 2, 0));
            edit("removed", () => doc.RemoveMarker("gate"));
            edit("removed twice", () => doc.RemoveMarker("gate"));
            TileMarker well = doc.FindMarker("well")!;
            edit("renamed, not marked", () => well.Name = "spring");
            edit("marked", () => region.Dirty = true);
            edit("fields", () =>
            {
                (well.X, well.Z, well.Plane) = (9, 9, 0);
                well.Tags = ["dry"];
                region.Dirty = true;
            });
            edit("row added", () =>
            {
                region.Markers.Add(new TileMarker { Name = "row", X = 5, Z = 5 });
                region.Dirty = true;
            });
            edit("rows cleared", () =>
            {
                region.Markers.Clear();
                region.Dirty = true;
            });
        });
        Case("regions", (_, doc, edit) =>
        {
            edit("created", () => doc.GetOrCreateRegion(new RegionCoord(4, 4)));
            edit("created twice", () => doc.GetOrCreateRegion(new RegionCoord(4, 4)));
            edit("removed", () => doc.RemoveRegion(new RegionCoord(1, 0)));
            edit("deleted", () => doc.DeleteRegion(new RegionCoord(-1, 0)));
            edit("deleted twice", () => doc.DeleteRegion(new RegionCoord(-1, 0)));
            edit("deleted while changed", () =>
            {
                doc.SetUnderlay(0, 0, 0, 5);
                doc.DeleteRegion(new RegionCoord(0, 0));
            });
            edit("the last one deleted", () => doc.DeleteRegion(new RegionCoord(4, 4)));
        });
        Case("header", (_, doc, edit) =>
        {
            edit("id", () => doc.Id = "renamed");
            edit("name", () => doc.DisplayName = "Renamed");
            edit("tile size", () => doc.TileSize = 2f);
            edit("plane height", () => doc.PlaneHeight = 4.125f);
            edit("next id", () => doc.NextObjectId = 12345);
            edit("catalog added", () => doc.CatalogPaths.Add("../more.json"));
            edit("catalogs swapped", () => (doc.CatalogPaths[0], doc.CatalogPaths[1]) = (doc.CatalogPaths[1], doc.CatalogPaths[0]));
            edit("catalog removed", () => doc.CatalogPaths.RemoveAt(0));
            edit("no catalog", () => doc.CatalogPaths.Clear());
        });
        Case("foliage", (_, doc, edit) =>
        {
            edit("added", () => doc.SetFoliageLayer(SaveWorlds.Foliage("reeds", 1)));
            edit("replaced in place", () => doc.SetFoliageLayer(SaveWorlds.Foliage("grass", first: 200)));
            edit("density", () => doc.SetFoliageLayer(doc.GetFoliageLayer("reeds")!.WithDensity([.. Enumerable.Repeat((byte)9, 12)])));
            edit("every ground, no rule", () => doc.SetFoliageLayer(new TileFoliageLayer("moss", 0, 0f, 0f, 1f, 1, 1, [1], 0, 1f, 1f, 1f, 0f,
                [new TileFoliageArchetype("moss", 1f)], excludeIndoors: false, excludeSolidObjects: false)));
            edit("on a plane the world has not", () => doc.SetFoliageLayer(SaveWorlds.Foliage("high", 2)));
            edit("removed", () => doc.RemoveFoliageLayer("grass"));
            edit("removed twice", () => doc.RemoveFoliageLayer("grass"));
            edit("all removed", () =>
            {
                doc.RemoveFoliageLayer("moss");
                doc.RemoveFoliageLayer("reeds");
            });
        });
        Case("clearance", (_, doc, edit) =>
        {
            edit("rule replaced", () => doc.SetClearance(doc.Clearance!.WithRule(new TileClearanceRule("paths", ["road"], ["tree", "rock"], 0.5f))));
            edit("rule added", () => doc.SetClearance(doc.Clearance!.WithRule(new TileClearanceRule("wells", ["well"], ["crate"]))));
            edit("rule removed", () => doc.SetClearance(doc.Clearance!.WithoutRule("doors stay free")));
            edit("other settings", () => doc.SetClearance(doc.Clearance!.With("other", 1f, null)));
            edit("no rules and no root", () => doc.SetClearance(new TileClearanceSettings("")));
            edit("gone", () => doc.SetClearance(null));
        });
        DocumentRules(cases);
        cases.Add("edits/planes", c =>
        {
            var doc = new TileWorldDocument { Id = "planes", PlaneCount = 7 };
            c.Save("no region", doc);
            doc.PlaneCount = 1;
            doc.GetOrCreateRegion(new RegionCoord(0, 0));
            c.Save("one plane", doc);
            doc.DeleteRegion(new RegionCoord(0, 0));
            doc.PlaneCount = 9;
            doc.SetUnderlay(doc.GetOrCreateRegion(new RegionCoord(0, 0)).Coord.OriginX, 0, 8, 1);
            c.Save("nine planes", doc);
            c.Load("loaded");
        });
    }
}
