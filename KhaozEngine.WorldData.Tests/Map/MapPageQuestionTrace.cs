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

    internal static string Groups()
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
        return groups.ToString();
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
            if (entry is not null) index.AddIndex(page, [entry]);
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
