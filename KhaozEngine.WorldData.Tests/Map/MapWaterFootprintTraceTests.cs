using System;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterFootprintTraceTests
{
    const string FileName = "water-footprints.tsv";

    [Fact]
    public void Water_footprint_rectangles_preserve_source_owner_and_released_row_edges()
    {
        var trace = new StringBuilder();
        var frame = MapLatticeFrame.ImportedMetreCentimetre with { RowDirection = MapRowDirection.PositiveZ };
        var full = Enumerable.Range(0, MapPatchKey.SlotCells * MapPatchKey.SlotCells).ToArray();
        var a = Footprint("a", 0, 0, 0, 1, 3, 64, 65, 67, 128, 131, 195, 256, 257);
        var b = Footprint("b", 0, 0, 0, 1, 2, 66, 130, 196);
        Add("first-source", frame, a, b);
        Add("other-source-first", frame, b, a);
        Add("full-fast", frame, Footprint("full", 1, 2, full));
        var lowest = Footprint("lowest", 0, long.MinValue / MapPatchKey.SlotCells, full);
        Add("lowest-rows", frame, lowest);
        Add("lowest-overflow", frame with { CellUnitMetres = new(3, 4) }, lowest);
        Add("negative-z-slot-edge", frame with { RowDirection = MapRowDirection.NegativeZ },
            Footprint("east", 1, 0, 0, 64), Footprint("west", 0, 0, 63, 127));
        Add("missing-next-row", frame, Footprint("detached", -1, -1, 63, 127, 255, 447));
        Add("no-cells", frame, Footprint("empty", 0, 0));

        AddScoped("scoped-owner", "sea", false, 10);
        AddScoped("scoped-alias", "alias", false, 10);
        AddScoped("scoped-first-refusal", "sea", false, 2);
        AddScoped("scoped-unplaced-lattice", "sea", true, 10);

        string actual = trace.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_FOOTPRINT_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, FileName), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", FileName)), actual);

        void AddScoped(string name, string space, bool missingLattice, int limit)
        {
            var floor = new MapPatchKey("floor", 0, 0);
            var set = new MapSurfaceSet();
            set.Refs.Add(new("floor", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, new string('a', 64)));
            var patch = new MapSurfacePatch
            {
                Key = floor, Width = 3, Depth = 2, Heights = new int[12], Cells = new MapSurfaceCell[6], Presence = [63]
            };
            var sea = new MapRecordRef("sea", floor);
            var alias = new MapRecordRef("alias", floor);
            var lower = new MapBoundRef(MapBoundKind.SupportFloor, "floor", null);
            var open = new MapBoundRef(MapBoundKind.OpenTop, null, null);
            patch.Records.Add(new MapSpaceDoc("sea", MapSpaceKind.Exterior, null, null, [], [], [], []));
            patch.Records.Add(new MapSpaceDoc("alias", MapSpaceKind.Exterior, null, sea, [], [], [], []));
            patch.Records.Add(new MapSpaceFootprint("z-sea", sea, floor, [0, 64], lower, open));
            patch.Records.Add(new MapSpaceFootprint("a-alias", alias, floor, [0, 1, 64, 65], lower, open));
            if (missingLattice)
                patch.Records.Add(new MapSpaceFootprint("unplaced", sea, new("other-floor", 0, 0), [0], lower, open));
            set.Patches.Add(floor, patch);
            var view = MapScopedSurfaces.CompleteView(set);
            var meter = new MapWaterWorkMeter(new(MaxFootprintCells: limit));
            trace.Append(name).Append('\t');
            try
            {
                var rows = MapWaterFootprints.Of(view, space, new(new(0, 1), new(0, 1)), new(new(2, 1), new(2, 1)),
                    out bool complete, out int inspected, out var patches, meter);
                trace.Append(complete ? '1' : '0').Append(',').Append(inspected).Append(',').Append(patches.Count)
                    .Append('\t').Append(string.Join("|", rows.Select(r => r.Footprint.Id)));
            }
            catch (MapWaterCapacityException error)
            {
                trace.Append(error.Finding.Budget).Append(',').Append(error.Finding.ActualCount).Append(',')
                    .Append(error.Finding.Limit).Append(',').Append(meter.Work.FootprintCells);
            }
            trace.Append('\n');
        }

        void Add(string name, MapLatticeFrame lattice, params MapSpaceFootprint[] readings)
        {
            var rows = new MapWaterFootprintRows();
            foreach (var footprint in readings)
                rows.Add(footprint);
            trace.Append(name).Append('\t');
            try
            {
                var rectangles = MapWaterFootprints.Merge("sea", lattice, readings[0].Lower, readings[0].Upper, rows);
                string text = string.Join("|", rectangles.Select(r =>
                    $"{r.Footprint.Id},{r.CellMinX},{r.CellMinZ},{r.CellMaxX},{r.CellMaxZ},{r.Min.X},{r.Min.Z},{r.Max.X},{r.Max.Z}"));
                trace.Append(text.Length == 0 ? "-" : text);
            }
            catch (MapExactOverflowException) { trace.Append("overflow"); }
            trace.Append('\n');
        }
    }

    static MapSpaceFootprint Footprint(string id, long x, long z, params int[] cells)
    {
        var patch = new MapPatchKey("floor", x, z);
        return new(id, new("sea", patch), patch, cells,
            new(MapBoundKind.SupportFloor, "floor", null), new(MapBoundKind.OpenTop, null, null));
    }
}
