using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Spaces;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Interiors;

[Trait("Issue", "2380")]
public sealed class MapMembershipFootprintLookupTests
{
    const long Steps = 1 << 20;
    // Lattice cells on both sides of the patch borders at zero, with holes, and one patch far away.
    static readonly (long X, long Z)[] Listed =
    [
        (-2, -2), (-1, -2), (0, -2), (-2, -1), (-1, -1), (0, -1), (1, -1), (-1, 0), (0, 0), (2, 0), (0, 1), (2, 2),
        (62, 3), (63, 3), (64, 3), (-65, -64), (-64, -64), (64_000_000, -64_000_001),
    ];

    [Theory]
    [InlineData(MapRowDirection.PositiveZ, 3, 1)]
    [InlineData(MapRowDirection.NegativeZ, 3, 1)]
    [InlineData(MapRowDirection.NegativeZ, 1, 3)]
    public void FootprintWithoutPose_TestsOneCellAndAnswersAsItsPolygons(MapRowDirection rows, int numerator, int denominator)
    {
        var frame = new MapLatticeFrame(new(numerator, denominator), new(1, 100), rows, MapHeightDatum.WorldY0);
        var view = View(frame);
        var prepared = new MapMembershipPreparedView(view, null);
        var exact = new MapMembershipExact();
        var unit = frame.CellUnitMetres.Exact();
        long[] offsets = [-1, 0, 1, Steps / 2, Steps - 1, Steps, Steps + 1];
        var points = new List<MapExactXz>();
        foreach (var (x, z) in Listed)
            foreach (long du in offsets)
                foreach (long dv in offsets)
                {
                    var row = new MapExactValue(z * Steps + dv, Steps).Multiply(unit);
                    points.Add(new(new MapExactValue(x * Steps + du, Steps).Multiply(unit),
                        rows == MapRowDirection.NegativeZ ? row.Negate() : row));
                }

        var wrong = new List<string>();
        foreach (var footprint in prepared.Footprints)
        {
            var polygons = footprint.Record.SlotCells.Select(slot => new MapMembershipPolygon(
                MapEffectiveGeometry.CellPolygon(view, footprint.Record.Lattice, slot), cell: true)).ToArray();
            int inside = 0;
            foreach (var point in points)
            {
                bool expected = polygons.Any(p => p.Contains(point, exact));
                long before = exact.CellsTested;
                bool actual = footprint.Contains(point, exact);
                long tested = exact.CellsTested - before;
                if (actual != expected || tested > 1) wrong.Add($"{footprint.Record.Id} {point}: {actual}/{expected}, {tested} cells");
                if (actual) inside++;
            }
            Assert.InRange(inside, 1, points.Count - 1);
        }
        Assert.Empty(wrong.Take(8));
    }

    [Fact]
    public void FootprintPointBeyondTheDivision_IsStillDecidedByItsCells()
    {
        var frame = new MapLatticeFrame(new(5, 7), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);
        var footprints = new MapMembershipPreparedView(View(frame), null).Footprints;
        var tiny = new MapExactValue(1, 1L << 62);
        var inside = new MapExactXz(tiny, tiny);
        var outside = new MapExactXz(new(7L << 60, 1), tiny);
        Assert.Equal((0L, 0L), MapSpaceGeometry.Cell(frame, inside));
        Assert.Throws<MapExactOverflowException>(() => MapSpaceGeometry.Cell(frame, outside));

        var exact = new MapMembershipExact();
        Assert.Single(footprints, f => f.Contains(inside, exact));
        Assert.DoesNotContain(footprints, f => f.Contains(outside, exact));
    }

    static MapScopedSurfaces View(MapLatticeFrame frame)
    {
        var set = new MapSurfaceSet();
        set.Refs.Add(new("floor", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
        var space = new MapSpaceDoc("world", MapSpaceKind.Exterior, null, null, Array.Empty<string>(),
            Array.Empty<MapBoundaryRef>(), Array.Empty<MapBoundaryRef>(), Array.Empty<MapRecordRef>());
        MapPatchKey? anchor = null;
        int index = 0;
        foreach (var slot in Listed.GroupBy(c => MapPatchKey.ForCell("floor", c.X, c.Z)).OrderBy(g => g.Key))
        {
            var patch = MixedResolutionFixtures.Patch(slot.Key, 64, 64, (_, _) => 0);
            Array.Fill(patch.Presence, ulong.MaxValue);
            if (anchor is null) { anchor = slot.Key; patch.Records.Add(space); }
            patch.Records.Add(new MapSpaceFootprint($"cells-{index++}", new("world", anchor.Value), slot.Key,
                slot.Select(c => MapLowerCellClassifier.SlotCell(c.X, c.Z)).Order().ToArray(),
                CaveFixtures.Floor("floor"), CaveFixtures.OpenTop));
            set.Patches.Add(slot.Key, patch);
        }
        return MapScopedSurfaces.CompleteView(set);
    }
}
