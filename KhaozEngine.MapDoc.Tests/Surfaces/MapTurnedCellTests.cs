using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class MapTurnedCellTests
{
    const string Floor = "floor";

    static readonly (MapRational Unit, MapRowDirection Rows, MapEffectiveTransform Pose)[] Lattices =
    {
        (new(1, 1), MapRowDirection.PositiveZ, new(3.25, 0, -7.5, 0.6, 1)),
        (new(1, 1), MapRowDirection.NegativeZ, new(-41.125, 2, -19.75, -2.2, 1.7)),
        (new(3, 4), MapRowDirection.NegativeZ, new(-0.5, 0, 0.125, 1.0 / 1024, 0.25)),
        (new(1, 2), MapRowDirection.PositiveZ, new(120.75, -1, 64.5, 4.4, 2.5)),
    };

    [Fact]
    public void Points_in_and_around_turned_cells_answer_as_asking_all_nine_cells_does()
    {
        var random = new Random(741);
        MapScopedSurfaces reads = OneReadPatch();
        int proven = 0, asked = 0;
        foreach (var (unit, rows, pose) in Lattices)
        {
            MapLatticeFrame frame = Frame(unit, rows);
            var kernel = new MapResourceTransform(pose);
            for (int i = 0; i < 26_000; i++)
            {
                long column = random.Next(-70, 70), row = random.Next(-70, 70);
                MapExactXz[] corners = Corners(frame, kernel, column, row);
                MapExactXz point = (i % 2) == 0 ? Inside(corners, random) : NearAnEdge(corners, random);
                if (Proven(frame, kernel, point)) proven++;
                asked++;
                Same(frame, kernel, point, i % 5 == 0 ? reads : null);
            }
        }
        Assert.True(asked >= 100_000);
        Assert.InRange(proven, asked / 4, asked - asked / 4);
    }

    [Fact]
    public void Edges_corners_and_their_neighbouring_values_answer_as_asking_all_nine_cells_does()
    {
        foreach (var (unit, rows, pose) in Lattices)
        {
            MapLatticeFrame frame = Frame(unit, rows);
            var kernel = new MapResourceTransform(pose);
            MapExactXz[] corners = Corners(frame, kernel, -3, 5);
            for (int edge = 0; edge < 4; edge++)
                foreach (MapExactXz on in new[] { corners[edge], Between(corners[edge], corners[(edge + 1) % 4], new(1, 2)) })
                {
                    Same(frame, kernel, on, null);
                    foreach (double x in Around(on.X.ToDouble()))
                        foreach (double z in Around(on.Z.ToDouble()))
                            Same(frame, kernel, new(Exact(x), Exact(z)), null);
                }
        }
        static double[] Around(double value) => [Math.BitDecrement(value), value, Math.BitIncrement(value)];
    }

    [Theory]
    [InlineData(999_000, 0, 1)]
    [InlineData(0, -999_000, 1.7)]
    public void Points_at_the_representable_limit_are_refused_where_a_neighbouring_cell_is(double x, double z, double scale)
    {
        var random = new Random(742);
        MapScopedSurfaces reads = OneReadPatch();
        MapLatticeFrame frame = Frame(new(1, 1), MapRowDirection.PositiveZ);
        var kernel = new MapResourceTransform(new(x, 0, z, 0.6, scale));
        int refused = 0, answered = 0;
        for (int i = 0; i < 2_000; i++)
        {
            double worldX = x == 0 ? random.NextDouble() * 40 : Math.CopySign(999_996 + random.NextDouble() * 6, x);
            double worldZ = z == 0 ? random.NextDouble() * 40 : Math.CopySign(999_996 + random.NextDouble() * 6, z);
            if (Same(frame, kernel, new(Exact(worldX), Exact(worldZ)), i % 2 == 0 ? reads : null)) answered++;
            else refused++;
        }
        Assert.True(refused > 100 && answered > 100);
    }

    [Theory]
    [InlineData(500_000, -700_000)]
    [InlineData(2_000_000, 0)]
    [InlineData(1_000_000_000_000_000_000, 5)]
    public void Points_far_from_every_read_cell_answer_or_refuse_as_asking_all_nine_cells_does(long x, long z)
    {
        MapScopedSurfaces reads = OneReadPatch();
        foreach (var (unit, rows, pose) in Lattices)
        {
            var point = new MapExactXz(new(x, 1), new(z, 1));
            Same(Frame(unit, rows), new(pose), point, null);
            Same(Frame(unit, rows), new(pose), point, reads);
        }
    }

    [Theory]
    [InlineData(999_000)]
    [InlineData(500_000)]
    public void A_shallow_turn_preserves_refusal_at_the_reach_limit(int originX)
    {
        MapLatticeFrame frame = Frame(new(1, 1), MapRowDirection.PositiveZ);
        var kernel = new MapResourceTransform(new(originX, 0, 0, 1.0 / 1024, 1));
        long metresToLimit = 1_000_000 - originX;
        MapExactXz inside = kernel.Xz(new(new(2 * metresToLimit - 11, 2), new(1, 2)));
        MapExactXz outside = kernel.Xz(new(new(2 * metresToLimit - 1, 2), new(1, 2)));

        Assert.True(Same(frame, kernel, inside, null));
        Assert.False(Same(frame, kernel, outside, null));
        Assert.True(Proven(frame, kernel, inside));
        Assert.False(Proven(frame, kernel, outside));
    }

    [Theory]
    [InlineData(64, 3, false)]
    [InlineData(64, 5, true)]
    [InlineData(128, 5, false)]
    public void The_smallest_cell_requires_clearance_from_the_edge(int cellsPerMetre, int edgeStep, bool proven)
    {
        MapLatticeFrame frame = Frame(new(1, cellsPerMetre), MapRowDirection.PositiveZ);
        var kernel = new MapResourceTransform(new(0, 0, 0, 1.0 / 1024, 1));
        MapExactXz point = kernel.Xz(new(new(edgeStep, 4096L * cellsPerMetre), new(1, 2L * cellsPerMetre)));

        Assert.True(Same(frame, kernel, point, null));
        Assert.Equal(proven, Proven(frame, kernel, point));
    }

    [Fact]
    public void Cells_and_poses_outside_the_proof_answer_or_refuse_as_asking_all_nine_cells_does()
    {
        MapScopedSurfaces reads = OneReadPatch();
        var point = new MapExactXz(new(1001, 1000), new(2003, 1000));
        MapLatticeFrame tiny = Frame(new(1, 1_000_000), MapRowDirection.PositiveZ);
        Same(tiny, new(new(0, 0, 0, 0.6, 1)), point, null);
        foreach (MapScopedSurfaces? view in new[] { null, reads })
            Same(Frame(new(1, 1), MapRowDirection.PositiveZ), new(new(0, double.NaN, 0, 0.6, 1)), new(new(901, 2), new(901, 2)), view);
    }

    static MapLatticeFrame Frame(MapRational unit, MapRowDirection rows) => new(unit, new(1, 100), rows, MapHeightDatum.WorldY0);

    static MapExactXz[] Corners(MapLatticeFrame frame, MapResourceTransform kernel, long column, long row) =>
        MapEffectiveGeometry.CellPolygon(frame, kernel, MapPatchKey.ForCell(Floor, column, row), MapLowerCellClassifier.SlotCell(column, row));

    static bool Proven(MapLatticeFrame frame, MapResourceTransform kernel, MapExactXz point)
    {
        var (x, z) = MapEffectiveGeometry.TurnBack(frame, kernel.Transform, point.X.ToDouble(), point.Z.ToDouble());
        return MapTurnedCellProof.Holds(frame, kernel.Transform, x, z);
    }

    static MapExactXz Between(MapExactXz from, MapExactXz to, MapExactValue part) => new(
        from.X.Add(to.X.Subtract(from.X).Multiply(part)), from.Z.Add(to.Z.Subtract(from.Z).Multiply(part)));

    static MapExactXz Inside(MapExactXz[] corners, Random random)
    {
        MapExactValue across = new(random.Next(0, 4097), 4096), along = new(random.Next(0, 4097), 4096);
        return Between(Between(corners[0], corners[1], across), Between(corners[3], corners[2], across), along);
    }

    static MapExactXz NearAnEdge(MapExactXz[] corners, Random random)
    {
        int edge = random.Next(4);
        MapExactXz on = Between(corners[edge], corners[(edge + 1) % 4], new(random.Next(0, 65), 64));
        double x = on.X.ToDouble(), z = on.Z.ToDouble();
        double step = random.Next(8) == 0 ? 0 : Math.ScaleB(random.Next(2) == 0 ? 1 : -1, -random.Next(6, 45));
        return new(Exact(x + step), Exact(z + (random.Next(2) == 0 ? step : -step)));
    }

    static MapExactValue Exact(double value)
    {
        int shift = 62 - Math.Max(0, Math.ILogB(value) + 1);
        return new((long)Math.ScaleB(value, shift), 1L << shift);
    }

    static MapScopedSurfaces OneReadPatch()
    {
        var set = new MapSurfaceSet();
        set.Refs.Add(new(Floor, Frame(new(1, 1), MapRowDirection.PositiveZ), MapSurfaceRole.SupportFloor,
            MapPresencePolicy.Native, null, null, ""));
        var key = new MapPatchKey(Floor, 0, 0);
        set.Patches.Add(key, new()
        {
            Key = key,
            Width = 1,
            Depth = 1,
            Heights = new int[4],
            Cells = new[] { CompilerFixtures.Full },
            Presence = new[] { 1UL },
        });
        return MapScopedSurfaces.CompleteView(set);
    }

    static bool Same(MapLatticeFrame frame, MapResourceTransform kernel, MapExactXz point, MapScopedSurfaces? reads)
    {
        object expected = Outcome(() => AllNine(frame, kernel, point)
            .Where(c => reads is null || reads.HasRead(MapPatchKey.ForCell(Floor, c.X, c.Z))));
        object actual = Outcome(() => MapEffectiveGeometry.TurnedCellCandidates(frame, kernel, Floor, point, reads));
        Assert.Equal(expected, actual);
        return expected is string;
    }

    static object Outcome(Func<IEnumerable<(long X, long Z)>> ask)
    {
        try { return string.Join(";", ask()); }
        catch (MapDocumentException error) { return (error.GetType(), error.Reason, error.ActualNumber, error.Operation); }
        catch (Exception error) when (error is MapExactOverflowException or OverflowException) { return error.GetType(); }
    }

    // The answer as it was before one cell could be asked alone.
    static List<(long X, long Z)> AllNine(MapLatticeFrame frame, MapResourceTransform kernel, MapExactXz world)
    {
        var (x, z) = InverseCell(frame, kernel.Transform, world.X.ToDouble(), world.Z.ToDouble());
        var result = new List<(long, long)>();
        for (long row = checked(z - 1); row <= checked(z + 1); row++)
            for (long column = checked(x - 1); column <= checked(x + 1); column++)
            {
                var key = MapPatchKey.ForCell(Floor, column, row);
                var polygon = MapEffectiveGeometry.CellPolygon(frame, kernel, key, MapLowerCellClassifier.SlotCell(column, row));
                if (MapEffectiveGeometry.Contains(polygon, world, halfOpen: true)) result.Add((column, row));
            }
        return result;
    }

    static (long X, long Z) InverseCell(MapLatticeFrame frame, MapEffectiveTransform pose, double worldX, double worldZ)
    {
        var (s, c) = MapYawMath.SinCos(pose.YawRadians);
        double dx = worldX - pose.X, dz = worldZ - pose.Z;
        double x = (c * dx - s * dz) / pose.Scale / frame.CellUnitMetres.Exact().ToDouble();
        double z = (s * dx + c * dz) / pose.Scale / frame.CellUnitMetres.Exact().ToDouble();
        if (frame.RowDirection == MapRowDirection.NegativeZ) z = -z;
        return (checked((long)Math.Floor(x)), checked((long)Math.Floor(z)));
    }
}
