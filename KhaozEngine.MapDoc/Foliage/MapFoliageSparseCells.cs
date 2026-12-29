using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Foliage;

internal sealed class MapFoliageSparseCells(MapScopedSurfaces view)
{
    internal List<(MapPatchKey Key, List<(long X, long Z)> Cells)> Find(string surface, long x0, long z0, long x1, long z1,
        Func<MapPatchKey, MapSurfacePatch?> patchFor, out long steps)
    {
        steps = 0;
        var first = MapPatchKey.ForCell(surface, x0, z0);
        var last = MapPatchKey.ForCell(surface, x1 - 1, z1 - 1);
        var result = new List<(MapPatchKey, List<(long, long)>)>();
        foreach (var key in ReadKeys(first with { SlotX = long.MinValue }, last with { SlotX = long.MaxValue }))
        {
            if (key.SlotX < first.SlotX || key.SlotX > last.SlotX) continue;
            // Failed explicit reads precede every compile, even if the other patches in the grid have present cells.
            if (patchFor(key) is not { } patch) continue;
            long slotX = key.SlotX * MapPatchKey.SlotCells, slotZ = key.SlotZ * MapPatchKey.SlotCells;
            int left = Local(x0, slotX, patch.CellMinX, patch.Width);
            int right = Local(x1, slotX, patch.CellMinX, patch.Width);
            int top = Local(z0, slotZ, patch.CellMinZ, patch.Depth);
            int bottom = Local(z1, slotZ, patch.CellMinZ, patch.Depth);
            if (left >= right || top >= bottom) continue;

            _ = patch.IsPresent(left, top);
            steps++;
            var cells = Present(patch, slotX, slotZ, left, right, top, bottom, ref steps);
            if (cells.Count != 0) result.Add((key, cells));
        }
        return result;
    }

    IEnumerable<MapPatchKey> ReadKeys(MapPatchKey first, MapPatchKey last)
    {
        MapCoverageWitness witness = view.Witness;
        var present = witness.Present;
        var failed = witness.Unavailable;
        int p = LowerBound(present, first, static row => row.Key);
        int f = LowerBound(failed, first, static row => row.Key);
        while (true)
        {
            while (f < failed.Count && failed[f].Key.CompareTo(last) <= 0 && failed[f].What != "patch") f++;
            bool hasPresent = p < present.Count && present[p].Key.CompareTo(last) <= 0;
            bool hasFailed = f < failed.Count && failed[f].Key.CompareTo(last) <= 0;
            if (!hasPresent && !hasFailed) yield break;
            if (hasFailed && (!hasPresent || failed[f].Key.CompareTo(present[p].Key) < 0))
            {
                MapPatchKey key = failed[f++].Key;
                while (f < failed.Count && failed[f].Key == key) f++;
                yield return key;
            }
            else
            {
                MapPatchKey key = present[p++].Key;
                while (f < failed.Count && failed[f].Key == key) f++;
                yield return key;
            }
        }
    }

    static int LowerBound<T>(IReadOnlyList<T> list, MapPatchKey key, Func<T, MapPatchKey> keyOf)
    {
        int first = 0, last = list.Count;
        while (first < last)
        {
            int middle = first + (last - first) / 2;
            if (keyOf(list[middle]).CompareTo(key) < 0) first = middle + 1;
            else last = middle;
        }
        return first;
    }

    static int Local(long world, long slot, int min, int count) => (int)Int128.Clamp((Int128)world - slot - min, 0, count);

    static List<(long, long)> Present(MapSurfacePatch patch, long slotX, long slotZ, int left, int right, int top, int bottom, ref long steps)
    {
        var result = new List<(long, long)>();
        for (int row = top; row < bottom; row++)
        {
            int rowStart = row * patch.Width, stop = rowStart + right;
            for (int start = rowStart + left; start < stop;)
            {
                int offset = start % 64, width = Math.Min(64 - offset, stop - start);
                steps++;
                ulong bits = (patch.Presence[start / 64] >> offset) & (ulong.MaxValue >> (64 - width));
                while (bits != 0)
                {
                    int col = start - rowStart + BitOperations.TrailingZeroCount(bits);
                    result.Add((slotX + patch.CellMinX + col, slotZ + patch.CellMinZ + row));
                    bits &= bits - 1;
                }
                start += width;
            }
        }
        return result;
    }
}
