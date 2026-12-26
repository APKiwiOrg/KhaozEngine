using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    static void Editing(SaveCases cases, string format1)
    {
        TileWorldCatalogs catalogs = SaveWorlds.Catalogs(); // Shared by all cases, which only read it.
        void Script(string name, Action<SaveCase, TileEditingDocument> script) => cases.Add($"editing/{name}", c =>
        {
            TileWorldDocument doc = SaveWorlds.Generated(7, 2, Home, East);
            TileWorldFile.Save(doc, c.World);
            script(c, new TileEditingDocument(doc, catalogs));
        });
        void Case(string name, Func<TileEditingDocument, ITileCommand> command) => Script(name, (c, editing) =>
        {
            c.Try("done", () => editing.Execute(command(editing)));
            c.Save("done", editing.Document);
            c.Try("undone", () => editing.Undo());
            c.Save("undone", editing.Document);
            c.Try("done again", () => editing.Redo());
            c.Save("done again", editing.Document);
        });
        long Some(TileEditingDocument editing, int index = 0) => editing.Document.GetRegion(Home)!.Objects[index].Id;
        var seam = new TileRect(61, 2, 6, 4);

        Case("tiles", _ => new SetTilesCommand(seam, 0, 5, 2, TileOverlayShape.DiagonalHalf, 3, TileSettings.Blocked));
        Case("tiles above", _ => new SetTilesCommand(seam, 1, null, 3, null, null, null));
        Case("tiles outside", _ => new SetTilesCommand(new TileRect(126, 2, 6, 4), 0, 5, null, null, null, null));
        Case("heights", _ => new SetCornerHeightsCommand(seam, 0, [.. Enumerable.Range(0, 24).Select(i => (short)(i * 10))]));
        Case("heights above", _ => new SetCornerHeightsCommand(seam, 1, [.. Enumerable.Range(0, 24).Select(i => (short)(i * 10))]));
        Case("raise", e => TileEditOps.Raise(e.Document, seam, 0, 50, 0.75f));
        Case("flatten", e => TileEditOps.Flatten(e.Document, seam, 0, null));
        Case("smooth", e => TileEditOps.Smooth(e.Document, seam, 0, 3));
        Case("set heights", e => TileEditOps.SetHeights(e.Document, seam, 1, [.. Enumerable.Repeat((short)-5, 24)]));
        Case("import heights", _ => TileEditOps.ImportHeights(new PgmImage(3, 2, 255, [0, 100, 255, 30, 60, 90]), seam, 0, -100, 400));
        Case("place", _ => new PlaceObjectCommand(catalogs, "hall", 62, 3, 0, 1, ["new"]));
        Case("place an unknown shape", _ => new PlaceObjectCommand(catalogs, "nothing", 62, 3, 0, 1));
        Case("move", e => new MoveObjectCommand(catalogs, Some(e), 66, 9, 1));
        Case("turn", e => new RotateObjectCommand(catalogs, Some(e, 1), 7));
        Case("remove", e => new RemoveObjectCommand(catalogs, Some(e, 2)));
        Case("tags", e => new SetObjectTagsCommand(Some(e, 3), ["x", "y"]));
        Case("no tags", e => new SetObjectTagsCommand(Some(e, 3), null));
        Case("marker", _ => new SetMarkerCommand("gate", 3, 3, 0, ["a"]));
        Case("marker moved", _ => new SetMarkerCommand("marker 0 0 0", 70, 3, 1));
        Case("marker removed", _ => new RemoveMarkerCommand("marker 1 0 1"));
        Case("region created", _ => new CreateRegionCommand(North));
        Case("region that is there", _ => new CreateRegionCommand(East));
        Case("region deleted", _ => new DeleteRegionCommand(Home));
        Case("region that is not there", _ => new DeleteRegionCommand(North));
        Case("foliage", e => new SetFoliageLayerCommand(e.Document, SaveWorlds.Foliage("grass", 1, 99)));
        Case("foliage added", e => new SetFoliageLayerCommand(e.Document, SaveWorlds.Foliage("reeds")));
        Case("foliage removed", e => new RemoveFoliageLayerCommand(e.Document, "grass"));
        Case("clearance", e => new SetClearanceCommand(e.Document, e.Document.Clearance!.WithoutRule("paths")));
        Case("no clearance", e => new SetClearanceCommand(e.Document, null));
        Case("line", _ => TileEditOps.Line(catalogs, "wall", (58, 40), (68, 45), 0, 2));
        Case("scatter", e => TileEditOps.Scatter(e, "crate", new TileRect(50, 50, 30, 10), 0, 3, 2, 11));
        Case("group", e => new CompositeCommand("Group", [new SetTilesCommand(seam, 0, 1, null, null, null, null), new MoveObjectCommand(catalogs, Some(e), 64, 5, 0),
            new DeleteRegionCommand(East), new CreateRegionCommand(East), new SetTilesCommand(new TileRect(64, 0, 2, 2), 0, 3, null, null, null, null)]));
        Case("group that stops", _ => new CompositeCommand("Group", [new SetTilesCommand(seam, 0, 1, null, null, null, null), new DeleteRegionCommand(North)]));
        Case("snapshot", _ => new SnapshotRectCommand("Stamp", seam, [0, 1], doc =>
        {
            doc.SetUnderlay(63, 3, 1, 5);
            doc.SetCornerHeightCm(63, 3, 1, 700);
            doc.SetCornerHeightCm(67, 6, 0, 90);
            doc.AddObject("crate", 64, 4, 1, 0);
            doc.SetMarker("marker 0 0 1", 65, 4, 0);
        }));
        Case("prefab", e => TileEditOps.PlacePrefab(TilePrefabs.Extract(e.Document, catalogs, new TileRect(20, 20, 9, 5), 0, 2), 60, 10, 0, 1));

        Script("a drag is one step", (c, editing) =>
        {
            long id = Some(editing);
            for (int i = 0; i < 4; i++) editing.Execute(new MoveObjectCommand(catalogs, id, 61 + i, 20, 0));
            editing.SealGesture();
            editing.Execute(new MoveObjectCommand(catalogs, id, 66, 20, 0));
            c.Save("dragged", editing.Document);
            editing.Undo();
            c.Save("back to the seal", editing.Document);
            editing.Undo();
            c.Save("back to the start", editing.Document);
        });
        Script("an undo that fails", (c, editing) =>
        {
            editing.Execute(new SetTilesCommand(new TileRect(1, 1, 1, 1), 0, 5, null, null, null, null));
            editing.SealGesture();
            editing.Execute(new CompositeCommand("Group", [new SetTilesCommand(new TileRect(2, 2, 1, 1), 0, 2, null, null, null, null),
                new FailsOnce(new SetTilesCommand(new TileRect(3, 3, 1, 1), 0, 3, null, null, null, null)), new SetTilesCommand(new TileRect(4, 4, 1, 1), 0, 4, null, null, null, null)]));
            c.Save("done", editing.Document);
            c.Try("failed", () => editing.Undo());
            c.Save("failed", editing.Document);
            c.Try("undone again", () => editing.Undo());
            c.Save("undone again", editing.Document);
            c.Try("done again", () => editing.Redo());
            c.Save("done again", editing.Document);
        });
        Script("undone past a save", (c, editing) =>
        {
            for (ushort i = 1; i < 5; i++)
            {
                editing.Execute(new SetTilesCommand(new TileRect(i, i, 1, 1), 0, i, null, null, null, null));
                editing.SealGesture();
                if (i == 2)
                {
                    c.Save("saved in the middle", editing.Document);
                    editing.MarkSaved();
                }
            }
            for (int i = 0; i < 4; i++) editing.Undo();
            c.Save("everything undone", editing.Document);
            editing.Redo();
            editing.Execute(new DeleteRegionCommand(East));
            c.Save("another branch", editing.Document);
            editing.Undo();
            c.Save("the region is back", editing.Document);
            c.Load("loaded");
        });
    }

    // Its first undo stops before it takes anything back.
    sealed class FailsOnce(ITileCommand inner) : ITileCommand
    {
        bool _failed;

        public string Label => inner.Label;
        public IEnumerable<TileDirtyRect> DirtyRects => inner.DirtyRects;
        public void Apply(TileWorldDocument doc) => inner.Apply(doc);
        public bool TryMerge(ITileCommand next) => false;

        public void Revert(TileWorldDocument doc)
        {
            if (!_failed)
            {
                _failed = true;
                throw new NotSupportedException();
            }
            inner.Revert(doc);
        }
    }
}
