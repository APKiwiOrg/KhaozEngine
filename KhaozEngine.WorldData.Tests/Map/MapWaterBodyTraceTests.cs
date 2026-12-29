using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterBodyTraceTests
{
    const string FileName = "water-body-compile.tsv";

    [Fact]
    public void Water_bodies_publish_ordered_regions_and_the_reference_digest()
    {
        var text = new StringBuilder();
        AppendCase(text, "flat-open", "water", false, new());
        AppendCase(text, "empty-domain", "water", true, new());
        AppendCase(text, "unknown-medium", "lost", false, new());
        AppendCase(text, "pieces-before-medium", "lost", false, new(MaxPieces: 0));
        AppendCase(text, "footprint-before-bounds", "water", false, new(MaxFootprintCells: 0));
        AppendCase(text, "faces-before-emission", "water", false, new(MaxBoundFaces: 1));
        AppendCase(text, "triangle-cap", "water", false, new(MaxTriangles: 1));
        AppendCase(text, "prism-volume", "water", false, new(), occupied: true);
        AppendCase(text, "occupied-bound-refusal", "water", false, new(), occupied: true, upper: MapBoundKind.LegacyExteriorV1, connected: true);
        AppendCase(text, "occupied-retry-bound-limit", "water", false, new(MaxBoundFaces: 5, Reads: new(MaxPairChecks: 1)), occupied: true);
        AppendCase(text, "occupied-refinement-pair-limit", "water", false, new(Reads: new(MaxPairChecks: 1)), occupied: true);
        AppendCase(text, "occupied-missing-lattice", "water", false, new(), occupied: true, missingLattice: true);
        Match(FileName, text);
    }

    [Fact]
    public void Occupied_water_reports_and_hashes_its_long_cut_refusal()
    {
        var text = new StringBuilder();
        AppendCase(text, "occupied-long-cuts", "water", false, new(), occupied: true, longCuts: true);
        Match("water-body-clip-work.tsv", text);
    }

    static void Match(string filename, StringBuilder text)
    {
        string actual = text.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_BODY_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, filename), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", filename)), actual);
    }

    static void AppendCase(StringBuilder text, string name, string medium, bool empty, MapWaterCompileLimits limits, bool occupied = false,
        MapBoundKind upper = MapBoundKind.OpenTop, bool missingLattice = false, bool connected = false, bool longCuts = false)
    {
        var key = new MapPatchKey("floor", 0, 0);
        var frame = MapLatticeFrame.ImportedMetreCentimetre with { RowDirection = MapRowDirection.PositiveZ };
        var set = new MapSurfaceSet();
        set.Refs.Add(new("floor", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, new string('a', 64)));
        var patch = new MapSurfacePatch
        {
            Key = key, Width = connected ? 2 : 1, Depth = 1,
            Heights = Enumerable.Repeat(-200, connected ? 6 : 4).ToArray(),
            Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, default, 0, default, default), connected ? 2 : 1).ToArray(),
            Presence = [1]
        };
        var space = new MapRecordRef("pond", key);
        patch.Records.Add(new MapSpaceDoc("pond", MapSpaceKind.Exterior, null, null, [], [], [], []));
        patch.Records.Add(new MapSpaceFootprint("footprint", space, missingLattice ? new("absent", 0, 0) : key, [0],
            new(MapBoundKind.SupportFloor, "floor", null), new(upper, upper == MapBoundKind.OpenTop ? null : "floor", null)));
        var room = new MapRecordRef("room", key);
        if (occupied)
        {
            patch.Records.Add(new MapSpaceDoc(room.Id, MapSpaceKind.Room, space, null, [], [], [], []));
            if (longCuts)
            {
                var fine = frame with { CellUnitMetres = new(1, 1 << 20) };
                var nested = new MapRecordRef("nested-room", key);
                patch.Records.Add(new MapPrismDomain("volume", 1, room, space, "", "storey",
                    new(fine, [], [Outline(256, 65_536, 327_680)]), -1f, 1f));
                patch.Records.Add(new MapSpaceDoc(nested.Id, MapSpaceKind.Room, room, null, [], [], [], []));
                patch.Records.Add(new MapPrismDomain("nested-volume", 1, nested, room, "", "storey",
                    new(fine, [], [Outline(252, 81_920, 311_296)]), -0.5f, 0.5f));
            }
            else
                patch.Records.Add(new MapPrismDomain("volume", 1, room, space, "", "storey",
                    new(frame, [new(0, 0, 1, 1)], []), -0.5f, 0.5f));
        }
        if (connected)
        {
            patch.Records.Add(new MapHorizontalOpening("opening", key, [1]));
            patch.Records.Add(new MapVerticalLink("link", space, room, [new("opening", key)], [], []));
        }
        set.Patches.Add(key, patch);
        var view = occupied ? MapScopedSurfaces.CompleteEffective(new MapEffectiveContext(set,
            new Dictionary<string, MapEffectiveTransform>(), new string('c', 64),
            [new MapStoreyDoc(1, "storey", "Storey", null)])) : MapScopedSurfaces.CompleteView(set);
        var water = new MapWaterSet();
        water.Media.Add(new MapWaterMediumDoc("water", MapWaterMediumKind.Water, 0.75f));
        water.Bodies.Add(new MapWaterBodyDoc("pool", 0f, medium, "water-mat",
            new(frame, empty ? [] : [new(0, 0, 1, 1)], []), connected ? [space, room] : [space]));
        var answer = MapWaterCompiler.Compile(view, water, limits).Single();
        text.Append(name).Append('\t').Append(view.Witness.Present.Single(p => p.Key == key).Value).Append('\t');
        text.Append(answer.Status).Append('\t').Append(answer.Detail ?? "-").Append('\t').Append(answer.Digest).Append('\t');
        text.Append(answer.DeepestBedY is { } bed ? BitConverter.SingleToUInt32Bits(bed).ToString("x8", CultureInfo.InvariantCulture) : "-").Append('\t');
        var finding = answer.Finding;
        text.Append(finding is null ? "-" : ((int)finding.Reason).ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(finding?.OwnerId ?? "-").Append(',').Append(finding?.Budget ?? "-").Append(',')
            .Append(finding?.ActualCount?.ToString(CultureInfo.InvariantCulture) ?? "-").Append(',')
            .Append(finding?.Limit?.ToString(CultureInfo.InvariantCulture) ?? "-").Append(',')
            .Append(finding?.SurfaceId ?? "-").Append('\t');
        var work = answer.Work;
        text.Append(work.Pieces).Append(',').Append(work.PieceVertices).Append(',').Append(work.FootprintRects).Append(',')
            .Append(work.FootprintCells).Append(',').Append(work.BoundReads).Append(',').Append(work.UpperFaces).Append(',')
            .Append(work.LowerFaces).Append(',').Append(work.PairChecks).Append(',').Append(work.Triangles).Append(',')
            .Append(work.BoundSlots).Append(',').Append(work.BoundCells);
        foreach (var region in answer.Regions)
        {
            text.Append('|').Append(region.SpaceId).Append(',').Append(region.Kind);
            foreach (var triangle in region.Triangles)
                text.Append(':').Append(Point(triangle.A)).Append(';').Append(Point(triangle.B)).Append(';').Append(Point(triangle.C));
        }
        if (longCuts)
        {
            Assert.Equal(MapWaterCompileStatus.CapacityExceeded, answer.Status);
            var capacity = Assert.IsType<MapSceneCapacity>(answer.Capacity);
            Assert.Equal("MaxOccupiedClipWork", capacity.LimitName);
            text.Append('\t').Append(FormattableString.Invariant($"{capacity.LimitName},{capacity.Requested},{capacity.Allowance}"));
        }
        text.Append('\n');
    }

    static MapWaterRing Outline(int radius, int bottom, int top)
    {
        const int center = 786_432, stride = 256;
        var points = new List<MapLatticeAddress>(2 * radius + 3);
        for (int step = -radius; step <= radius; step++)
            points.Add(MapLatticeAddress.Corner(center + step * stride, bottom + step * step));
        points.Add(MapLatticeAddress.Corner(center + radius * stride, top));
        points.Add(MapLatticeAddress.Corner(center - radius * stride, top));
        return new(points);
    }

    static string Point(MapExactPoint p) => $"{p.X},{p.Y},{p.Z}";
}
