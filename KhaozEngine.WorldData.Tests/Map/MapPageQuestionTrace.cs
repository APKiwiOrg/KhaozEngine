using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using static KhaozEngine.Tests.WorldData.MapReading.MapPageTrace;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapPageQuestionTrace
{
    static readonly string[] Surfaces = ["\ue000", "\U00010000"];

    internal static string Groups(IReadOnlyList<int[]> killers)
    {
        var generator = new Generator();
        var groups = new StringBuilder();
        for (int group = 0; group < 100; group++)
        {
            MapSurfaceStorageIndex index = Manifest(generator);
            var rows = new StringBuilder();
            string sample = "";
            for (int question = 0; question < 1000; question++)
            {
                uint bits = generator.Next();
                long x = bits % 20U - 10L, z = (bits >> 8) % 20U - 10L;
                long width = ((bits >> 16) & 7U) + 1, depth = ((bits >> 20) & 7U) + 1;
                string surface = question % 11 == 0 ? "unknown" : Surfaces[(bits >> 24) & 1];
                string row = Ask(index, surface, new(x, z, x + width, z + depth), (int)((bits >> 26) & 7));
                if (question == (group * 7) % 1000) sample = row;
                rows.Append(row).Append('\n');
            }
            groups.Append(Group("lookup-" + group.ToString(CultureInfo.InvariantCulture), 1000, rows, sample));
        }
        Overlaps(generator, groups);
        Crowded(generator, groups);
        Killed(generator, groups, killers);
        SharedPage(groups);
        return groups.ToString();
    }

    /// <summary>Orders that drive the managed sort into its heap sort, made by an adversarial comparison.</summary>
    internal static IReadOnlyList<int[]> Killers()
    {
        const int n = 600;
        int[] values = Enumerable.Repeat(n, n).ToArray();
        int solid = 0, candidate = 0;
        int[] order = Enumerable.Range(0, n).ToArray();
        Array.Sort(order, (x, y) =>
        {
            if (values[x] == n && values[y] == n) values[x == candidate ? x : y] = solid++;
            if (values[x] == n) candidate = x;
            else if (values[y] == n) candidate = y;
            return values[x].CompareTo(values[y]);
        });
        // Ties above the partition pivots survive into the heap sort fallback.
        return [values, values.Select(value => Math.Min(value, 80)).ToArray()];
    }

    static MapSurfaceStorageIndex IndexOf(IEnumerable<MapDirectoryPageRef> directories) => new(directories,
        Surfaces.Select(s => new MapSurfaceRef(s, MapLatticeFrame.ImportedMetreCentimetre, default, default, null, null, "")));

    static string ManifestAnswer(List<MapDirectoryPageRef> pages, Generator generator, int questions,
        MapSlotRect? full = null)
    {
        MapSurfaceStorageIndex index;
        try { index = IndexOf(pages); }
        catch (MapDocumentException ex) { return Failure(ex); }
        var row = new Row("ok");
        if (full is { } range)
            foreach (MapDirectoryPageRef directory in index.Covering(Surfaces[0], range))
                row.Text(directory.Sha256[56..]);
        for (int question = 0; question < questions; question++)
        {
            MapSlotRect around = pages[(int)(generator.Next() % (uint)pages.Count)].Covers;
            string surface = Surfaces[generator.Next() % (uint)Surfaces.Length];
            var budget = new MapPageBudget((int)(generator.Next() % 64U));
            long metadata = 0, visits = 0, ranges = 0;
            budget.MetadataInspecting += () => metadata++;
            budget.PageVisiting += () => visits++;
            budget.RangeAdding += () => ranges++;
            row.Number((int)index.StatusOf(new(surface, around.MinX, around.MinZ)));
            try
            {
                foreach (MapDirectoryPageRef directory in index.Covering(surface, around, budget))
                {
                    budget.BeforeVisit();
                    row.Text(directory.Sha256[56..]);
                    budget.BeforeRange();
                }
                row.Text("ok");
            }
            catch (MapSurfaceCapacityException ex) when (ex.Capacity is { } capacity)
            {
                row.Text(Failure(MapDocumentRefusal.WorkCapacityExceeded, budget: capacity.LimitName,
                    actualCount: (long)capacity.Requested, limit: capacity.Allowance));
            }
            row.Number(metadata);
            row.Number(visits);
            row.Number(ranges);
        }
        return row.ToString();
    }

    static void Overlaps(Generator generator, StringBuilder groups)
    {
        long[] edges = [long.MinValue, long.MinValue + 1, -3, -2, -1, 0, 1, 2, 3, long.MaxValue - 1, long.MaxValue];
        (long, long) Side()
        {
            int from = (int)(generator.Next() % (uint)(edges.Length - 1));
            bool wide = generator.Next() % 4U == 0;
            int to = from + 1 + (wide ? (int)(generator.Next() % (uint)(edges.Length - 1 - from)) : 0);
            return (edges[from], edges[to]);
        }
        for (int set = 0; set < 10; set++)
        {
            var rows = new StringBuilder();
            string sample = "";
            for (int manifest = 0; manifest < 200; manifest++)
            {
                var pages = new List<MapDirectoryPageRef>();
                uint count = 2 + generator.Next() % 7U;
                for (uint i = 0; i < count; i++)
                {
                    string surface = Surfaces[generator.Next() % 2U];
                    var (minX, maxX) = Side();
                    var (minZ, maxZ) = Side();
                    pages.Add(new(surface, new(minX, minZ, maxX, maxZ), Name(i)));
                }
                string line = ManifestAnswer(pages, generator, 2);
                if (manifest == 0) sample = line;
                rows.Append(line).Append('\n');
            }
            groups.Append(Group("overlap-" + set.ToString(CultureInfo.InvariantCulture), 200, rows, sample));
        }
    }

    static void Crowded(Generator generator, StringBuilder groups)
    {
        for (int set = 0; set < 4; set++)
        {
            var pages = new List<MapDirectoryPageRef>();
            uint count = 200 + 200 * (uint)set + generator.Next() % 100U;
            for (uint i = 0; i < count; i++)
            {
                long x = i % 4U * 2L, z = i / 4U;
                pages.Add(new(Surfaces[i % 2U], new(x, z, x + 2, z + 1), Name(i)));
            }
            for (int i = pages.Count - 1; i != 0; i--)
            {
                int other = (int)(generator.Next() % (uint)(i + 1));
                (pages[i], pages[other]) = (pages[other], pages[i]);
            }
            string line = ManifestAnswer(pages, generator, 500);
            groups.Append(Group("crowded-" + set.ToString(CultureInfo.InvariantCulture), 500, new StringBuilder(line), line));
        }
    }

    static void Killed(Generator generator, StringBuilder groups, IReadOnlyList<int[]> killers)
    {
        for (int set = 0; set < killers.Count; set++)
        {
            var pages = killers[set].Select((x, row) =>
                new MapDirectoryPageRef(Surfaces[0], new(x, row, x + 1, row + 1), Name((uint)row))).ToList();
            var full = new MapSlotRect(0, 0, killers[set].Max() + 1, pages.Count);
            string line = ManifestAnswer(pages, generator, 500, full);
            groups.Append(Group("killer-" + set.ToString(CultureInfo.InvariantCulture), 501, new StringBuilder(line), line));
        }
    }

    // Residency belongs to the verified surface and range.
    static void SharedPage(StringBuilder groups)
    {
        var covers = new MapSlotRect(0, 0, 2, 2);
        var page = new MapIndexPageRef(covers, Name(3), 1);
        var first = new MapDirectoryPageRef(Surfaces[0], covers, Name(1));
        var second = new MapDirectoryPageRef(Surfaces[1], covers, Name(2));
        MapSurfaceStorageIndex index = IndexOf([first, second]);
        index.AddDirectory(first, [page]);
        index.AddDirectory(second, [page]);
        index.AddIndex(first.SurfaceId, page, [new(new(Surfaces[0], 0, 0), default, 0, 0, "", "", [], [], [], [], false)]);
        var row = new Row("S");
        row.Number((int)index.StatusOf(new(Surfaces[1], 0, 0)));
        row.Number((int)index.StatusOf(new(Surfaces[0], 1, 1)));
        row.Number((int)index.StatusOf(new(Surfaces[1], 1, 1)));
        string line = row.ToString();
        groups.Append(Group("shared-index-page", 1, new StringBuilder(line), line));
    }

    static MapSurfaceStorageIndex Manifest(Generator generator)
    {
        var directories = new List<MapDirectoryPageRef>();
        var resident = new List<(MapDirectoryPageRef Dir, MapIndexPageRef Page, MapSurfaceIndexEntry? Entry)>();
        for (uint slot = 0; slot < 64; slot++)
        {
            uint state = generator.Next(), id = (slot * 29 + 17) % 64;
            long x = id % 8 * 2 - 8L, z = id / 8 * 2 - 8L;
            var rect = new MapSlotRect(x, z, x + 2, z + 2);
            string surface = Surfaces[(state >> 3) & 1];
            var directory = new MapDirectoryPageRef(surface, rect, Name(id));
            var page = new MapIndexPageRef(rect, Name(id + 64), 1);
            directories.Add(directory);
            if (state % 5 == 0) continue;
            MapSurfaceIndexEntry? entry = state % 5 == 1 ? null :
                new(new(surface, x, z), default, 0, 0, "", "", [], [], [], [], state % 5 == 2);
            resident.Add((directory, page, entry));
        }
        var index = new MapSurfaceStorageIndex(directories,
            Surfaces.Select(s => new MapSurfaceRef(s, MapLatticeFrame.ImportedMetreCentimetre, default, default, null, null, "")));
        foreach (var (directory, page, entry) in resident)
        {
            index.AddDirectory(directory, [page]);
            if (entry is not null) index.AddIndex(directory.SurfaceId, page, [entry]);
        }
        return index;
    }

    static string Ask(MapSurfaceStorageIndex index, string surface, MapSlotRect query, int limit)
    {
        var budget = new MapPageBudget(limit);
        long metadata = 0, visits = 0, ranges = 0;
        budget.MetadataInspecting += () => metadata++;
        budget.PageVisiting += () => visits++;
        budget.RangeAdding += () => ranges++;
        var row = new Row("Q");
        row.Number((int)index.StatusOf(new(surface, query.MinX, query.MinZ)));
        try
        {
            foreach (MapDirectoryPageRef directory in index.Covering(surface, query, budget))
            {
                budget.BeforeVisit();
                row.Text(directory.Sha256[60..]);
                budget.BeforeRange();
            }
            row.Text("ok");
        }
        catch (MapSurfaceCapacityException ex) when (ex.Capacity is { } capacity)
        {
            row.Text(Failure(MapDocumentRefusal.WorkCapacityExceeded, budget: capacity.LimitName,
                actualCount: (long)capacity.Requested, limit: capacity.Allowance));
        }
        row.Number(metadata);
        row.Number(visits);
        row.Number(ranges);
        return row.ToString();
    }
}
