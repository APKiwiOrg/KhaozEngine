using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    const int WalkCount = 20, WalkSteps = 100;

    // Random edits, undos and redos around the seam of two regions, so that steps overlap often. A save follows each.
    static void Walks(SaveCases cases, string format1)
    {
        for (int walk = 1; walk <= WalkCount; walk++)
        {
            int seed = walk;
            cases.Add(string.Create(CultureInfo.InvariantCulture, $"walks/{walk:00}"), c => Walk(c, new SaveDice((ulong)seed)));
        }
    }

    static void Walk(SaveCase c, SaveDice dice)
    {
        TileWorldCatalogs catalogs = SaveWorlds.Catalogs();
        var doc = new TileWorldDocument { Id = "walk", DisplayName = "Walk", PlaneCount = 2 };
        foreach (RegionCoord coord in (RegionCoord[])[Home, East])
            for (int i = 0; i < 64; i++) doc.SetUnderlay(doc.GetOrCreateRegion(coord).Coord.OriginX + i, i, 0, 1);
        var editing = new TileEditingDocument(doc, catalogs);
        c.StartWalk(editing);
        int names = 0;
        for (int at = 0; at < WalkSteps; at++)
        {
            string step = at.ToString("000", CultureInfo.InvariantCulture);
            int roll = dice.Next(100);
            var kind = roll < 50 ? WalkEditKind.Execute : roll < 80 ? WalkEditKind.Undo : WalkEditKind.Redo;
            c.WalkEdit(step, kind, editing, () =>
            {
                if (kind == WalkEditKind.Undo) return editing.Undo();
                if (kind == WalkEditKind.Redo) return editing.Redo();
                if (dice.OneIn(3)) editing.SealGesture();
                editing.Execute(Any(0, []));
                return true;
            });
            c.Save(step, doc, force: dice.OneIn(20));
            if (dice.OneIn(4)) editing.MarkSaved();
            if (at % 25 == 24) c.Load($"{step}/loaded");
        }

        TileRect Rect() => new(dice.Next(56, 68), dice.Next(12), dice.Next(1, 5), dice.Next(1, 5));

        // Children of one group take different objects.
        ITileCommand Any(int level, HashSet<long> taken)
        {
            TileRect rect = Rect();
            TileObject? free = doc.AllObjects().Where(o => !taken.Contains(o.Id)).OrderBy(o => o.Id).Skip(dice.Next(4)).FirstOrDefault();
            switch (dice.Next(level == 0 ? 20 : 11))
            {
                case 0 or 1:
                    return new SetTilesCommand(rect, dice.Next(2), (ushort)dice.Next(6), dice.OneIn(2) ? (ushort)dice.Next(4) : null, dice.OneIn(2) ? (TileOverlayShape)dice.Next(4) : null,
                        dice.OneIn(2) ? dice.Next(4) : null, dice.OneIn(2) ? TileSettings.Blocked : null);
                case 2 or 3:
                    return new SetCornerHeightsCommand(rect, dice.Next(2), [.. Enumerable.Range(0, rect.Width * rect.Height).Select(_ => (short)dice.Next(-50, 300))]);
                case 4 or 5:
                    return new PlaceObjectCommand(catalogs, SaveWorlds.Shapes[dice.Next(6)], rect.X, rect.Z, dice.Next(2), dice.Next(4), dice.OneIn(3) ? ["placed"] : null);
                case 6 when free is not null:
                    taken.Add(free.Id);
                    return new RemoveObjectCommand(catalogs, free.Id);
                case 7 when free is not null:
                    taken.Add(free.Id);
                    return new RotateObjectCommand(catalogs, free.Id, dice.Next(4));
                case 8 when free is not null:
                    taken.Add(free.Id);
                    return new MoveObjectCommand(catalogs, free.Id, rect.X, rect.Z, dice.Next(2));
                case 9 when free is not null:
                    taken.Add(free.Id);
                    return new SetObjectTagsCommand(free.Id, dice.OneIn(3) ? null : [$"t{dice.Next(5)}"]);
                case 10:
                    return new SetMarkerCommand(dice.OneIn(3) ? $"m{names++}" : "m0", rect.X, rect.Z, dice.Next(2), dice.OneIn(2) ? ["a"] : null);
                case 11:
                    return new RemoveMarkerCommand("m0");
                case 12:
                    return new SnapshotRectCommand("Stamp", rect, [0, 1], world =>
                    {
                        world.SetUnderlay(rect.X, rect.Z, 1, 5);
                        world.SetCornerHeightCm(rect.X, rect.Z, 1, 700);
                        world.SetCornerHeightCm(rect.X1, rect.Z1, 0, 90);
                    });
                case 13:
                    return TileEditOps.PlacePrefab(TilePrefabs.Extract(doc, catalogs, rect, 0, 2, includeMarkers: false, includeDerivedHeights: dice.OneIn(2)), dice.Next(56, 68), dice.Next(12), 0, dice.Next(4));
                case 14:
                    return dice.OneIn(2) ? new DeleteRegionCommand(dice.OneIn(2) ? East : North) : new CreateRegionCommand(dice.OneIn(2) ? East : North);
                case 15:
                    return dice.OneIn(3) ? new RemoveFoliageLayerCommand(doc, "f0") : new SetFoliageLayerCommand(doc, SaveWorlds.Foliage($"f{dice.Next(2)}", dice.Next(2), (byte)dice.Next(256)));
                case 16:
                    return new SetClearanceCommand(doc, dice.OneIn(3) ? null : SaveWorlds.Clearance().With("m", 0.1f, $"w{dice.Next(3)}"));
                case > 16:
                    return new CompositeCommand("Group", [.. Enumerable.Range(0, dice.Next(2, 6)).Select(_ => Any(level + 1, taken))]);
                default:
                    return new SetTilesCommand(rect, 0, null, (ushort)dice.Next(1, 4), null, null, null);
            }
        }
    }
}
