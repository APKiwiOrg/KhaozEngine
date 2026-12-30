using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterOccupiedTraceTests
{
    const string FileName = "water-occupied.tsv";

    [Fact]
    public void Occupied_shapes_keep_logical_fragments_and_the_reference_budget()
    {
        var text = new StringBuilder();
        Add("open-floor", false, false, false, 20);
        Add("scope-clips-floor", false, false, true, 20);
        Add("prism-carves-floor", true, false, false, 20);
        Add("prism-ties-floor", true, true, false, 20);
        Add("footprint-budget-first", true, false, false, 3);

        string actual = text.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_OCCUPIED_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, FileName), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", FileName)), actual);

        void Add(string name, bool room, bool tie, bool partial, int cellAllowance)
        {
            var view = View(room, tie);
            var size = new MapExactValue(partial ? 1 : 2, 1);
            var limits = new MapWaterCompileLimits(MaxFootprintCells: cellAllowance);
            var meter = new MapWaterWorkMeter(limits);
            text.Append(name).Append('\t');
            try
            {
                var parts = MapWaterOccupiedPieces.Of(view, new(default, default), new(size, size), new(), meter);
                text.Append(parts.Count);
                foreach (var part in parts)
                    text.Append('|').Append(part.SpaceId).Append(',').Append(part.FragmentId).Append(',').Append(part.LowerBoundary.OwnerId)
                        .Append(',').Append(part.LowerBoundary.Role).Append(',').Append(part.UpperBoundary.OwnerId)
                        .Append(',').Append(part.UpperBoundary.Role).Append(':')
                        .Append(string.Join(";", part.Polygon.Select(p => $"{p.X},{p.Z},{part.Bottom(p)},{part.Top(p)?.ToString() ?? "-"}")));
            }
            catch (MapWaterCapacityException error)
            {
                var finding = error.Finding;
                text.Append((int)finding.Reason).Append(',').Append(finding.Budget).Append(',').Append(finding.ActualCount)
                    .Append(',').Append(finding.Limit);
            }
            var work = meter.Work;
            text.Append('\t').Append(work.FootprintCells).Append(',').Append(work.BoundSlots).Append(',')
                .Append(work.BoundCells).Append(',').Append(work.BoundReads).Append(',')
                .Append(work.LowerFaces).Append(',').Append(work.UpperFaces).Append(',').Append(work.PairChecks).Append('\n');
        }
    }

    static MapScopedSurfaces View(bool includeRoom, bool tie)
    {
        var key = new MapPatchKey("floor", 0, 0);
        var frame = MapLatticeFrame.ImportedMetreCentimetre with { RowDirection = MapRowDirection.PositiveZ };
        var set = new MapSurfaceSet();
        set.Refs.Add(new("floor", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, new string('e', 64)));
        var patch = new MapSurfacePatch { Key = key, Width = 2, Depth = 2, Heights = Enumerable.Repeat(-100, 9).ToArray(),
            Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, default, 0, default, default), 4).ToArray(), Presence = [15] };
        var parent = new MapRecordRef("sea", key);
        var room = new MapRecordRef("room", key);
        patch.Records.Add(new MapSpaceDoc("sea", MapSpaceKind.Exterior, null, null, [], [], [], []));
        patch.Records.Add(new MapSpaceFootprint("footprint", parent, key, [0, 1, 64, 65],
            new(MapBoundKind.SupportFloor, "floor", null), new(MapBoundKind.OpenTop, null, null)));
        if (includeRoom)
        {
            patch.Records.Add(new MapSpaceDoc("room", MapSpaceKind.Room, parent, null, [], [], [], []));
            patch.Records.Add(new MapPrismDomain("room-shape", 1, room, parent, "", "level-0",
                new(frame, [new(0, 0, 1, 1)], []), tie ? -1f : -0.5f, 0.5f));
        }
        set.Patches.Add(key, patch);
        var context = new MapEffectiveContext(set, new Dictionary<string, MapEffectiveTransform>(), new string('f', 64),
            [new(1, "level-0", "Level 0", null)]);
        return MapScopedSurfaces.CompleteEffective(context);
    }
}
