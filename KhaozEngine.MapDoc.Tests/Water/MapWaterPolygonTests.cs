using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Water;

public class MapWaterPolygonTests
{
    static MapWideRational W(long value) => MapWideRational.From(value);
    static MapWideXz P(long x, long z) => new(W(x), W(z));
    static MapWidePoint P3(long x, long y, long z) => new(W(x), W(y), W(z));
    static MapWideXz[] Ring(params (long X, long Z)[] points) => points.Select(p => P(p.X, p.Z)).ToArray();
    static MapWideXz[] Square(long minX, long minZ, long maxX, long maxZ) => Ring((minX, minZ), (maxX, minZ), (maxX, maxZ), (minX, maxZ));
    static MapWidePoint[] Flat(IReadOnlyList<MapWideXz> ring) => ring.Select(p => new MapWidePoint(p.X, default, p.Z)).ToArray();
    static MapWideRational Area(params IReadOnlyList<MapWideXz>[] polygons) => WaterFixtures.WideArea(polygons.Select(Flat).ToArray());

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void RingProductCarriesPast128BitsWithEitherSign(int sign)
    {
        Int128 value = ((Int128.One << 65) + ulong.MaxValue) * sign;
        var product = MapRingInteger256.Product(value, long.MaxValue);
        BigInteger exact = ((BigInteger)product.High << 128) + (BigInteger)product.Low;
        Assert.Equal((BigInteger)value * long.MaxValue, exact);
    }

    static MapWideXz[] Shape(string name) => name switch
    {
        "l" => Ring((0, 0), (4, 0), (4, 4), (2, 4), (2, 2), (0, 2)),
        "straight-vertex" => Ring((0, 0), (2, 0), (4, 0), (4, 4), (2, 4), (2, 2), (0, 2)),
        // The ear at (2, 0) has the diagonal (0, 2) to (4, 2), which passes through the reflex vertex (2, 2).
        "reflex-on-diagonal" => Ring((2, 0), (4, 2), (4, 4), (2, 2), (0, 4), (0, 2)),
        _ => throw new ArgumentException("unknown shape", nameof(name)),
    };

    [Theory]
    [InlineData("l")]
    [InlineData("straight-vertex")]
    [InlineData("reflex-on-diagonal")]
    public void Triangulate_CoversTheRingExactly(string shape)
    {
        MapWideXz[] ring = Shape(shape);
        Assert.False(MapWaterPolygons.IsConvex(ring));
        IReadOnlyList<MapWideXz[]> triangles = Assert.IsAssignableFrom<IReadOnlyList<MapWideXz[]>>(
            MapWaterPolygons.Triangulate(ring, new MapWaterWorkBudget()));
        Assert.All(triangles, t => Assert.True(MapWaterPolygons.Cross(t[0], t[1], t[2]).Sign > 0));
        Assert.Equal(Area(ring), Area(triangles.ToArray<IReadOnlyList<MapWideXz>>()));
        Assert.DoesNotContain(triangles, t => t.Contains(P(0, 2)) && t.Contains(P(2, 0)) && t.Contains(P(4, 2)));
    }

    [Fact]
    public void Triangulate_ClockwiseRing_ReturnsNull() =>
        Assert.Null(MapWaterPolygons.Triangulate(Ring((0, 0), (0, 4), (4, 4), (4, 0)), new MapWaterWorkBudget()));

    [Fact]
    public void SplitAtHeight_PinsTheBoundary()
    {
        MapWideRational y = W(0);
        MapWidePoint[] touchingBelow = { P3(0, 0, 0), P3(4, -1, 0), P3(0, -1, 4) };
        var (above, rest) = MapWaterPolygons.SplitAtHeight(touchingBelow, y);
        Assert.Empty(above);
        Assert.Equal(touchingBelow, Assert.Single(rest).ToArray());

        MapWidePoint[] touchingAbove = { P3(0, 0, 0), P3(4, 1, 0), P3(0, 1, 4) };
        (above, rest) = MapWaterPolygons.SplitAtHeight(touchingAbove, y);
        Assert.Equal(touchingAbove, Assert.Single(above).ToArray());
        Assert.Empty(rest);

        MapWidePoint[] level = { P3(0, 0, 0), P3(4, 0, 0), P3(0, 0, 4) };
        (above, rest) = MapWaterPolygons.SplitAtHeight(level, y);
        Assert.Empty(above);
        Assert.Equal(level, Assert.Single(rest).ToArray());

        MapWidePoint[] straddling = { P3(0, 0, 0), P3(4, 2, 0), P3(0, -2, 4) };
        (above, rest) = MapWaterPolygons.SplitAtHeight(straddling, y);
        Assert.Contains(P3(0, 0, 0), Assert.Single(rest));
        Assert.All(Assert.Single(above), p => Assert.True(p.Y.Sign >= 0));
        Assert.Equal(WaterFixtures.WideArea(straddling), WaterFixtures.WideArea(above).Add(WaterFixtures.WideArea(rest)));
    }

    [Fact]
    public void ClipToRect_KeepsPositiveAreaOnly()
    {
        MapWideXz min = P(0, 0), max = P(4, 4);
        Assert.Equal(W(4), Area(MapWaterPolygons.ClipToRect(Square(2, 2, 6, 6), min, max)));
        Assert.Equal(W(16), Area(MapWaterPolygons.ClipToRect(Square(0, 0, 4, 4), min, max)));
        Assert.Equal(W(6), Area(MapWaterPolygons.ClipToRect(Ring((2, 0), (6, 0), (2, 4)), min, max)));
        Assert.Empty(MapWaterPolygons.ClipToRect(Square(4, 0, 6, 4), min, max));
        Assert.Empty(MapWaterPolygons.ClipToRect(Square(4, 4, 6, 6), min, max));
        Assert.Empty(MapWaterPolygons.ClipToRect(Square(-2, 4, 2, 6), min, max));
        Assert.Empty(MapWaterPolygons.ClipToRect(Square(5, 5, 6, 6), min, max));
    }

    [Fact]
    public void BoundsSweep_MatchesEveryOverlappingPair()
    {
        var random = new Random(20261011);
        var bounds = new MapWaterPolygons.Bounds[300];
        for (int i = 0; i < bounds.Length; i++)
        {
            long x = random.Next(0, 40), z = random.Next(0, 40);
            bounds[i] = MapWaterPolygons.Bounds.Of(P(x, z), P(x + random.Next(0, 6), z + random.Next(0, 6)));
        }
        foreach (bool touching in new[] { true, false })
        {
            var expected = new List<(int, int)>();
            for (int a = 0; a < bounds.Length; a++)
                for (int b = a + 1; b < bounds.Length; b++)
                    if (touching ? bounds[a].OverlapsClosed(bounds[b]) : bounds[a].OverlapsOpen(bounds[b])) expected.Add((a, b));
            var actual = MapWaterBoundsSweep.Pairs(bounds, touching, new MapWaterWorkBudget()).ToList();
            Assert.Equal(expected, actual.Order());
        }
    }

    [Fact]
    public void BoundsCross_MatchesEveryOverlappingCrossPairInOrder()
    {
        var random = new Random(20261012);
        MapWaterPolygons.Bounds Box()
        {
            long x = random.Next(0, 40), z = random.Next(0, 40);
            return MapWaterPolygons.Bounds.Of(P(x, z), P(x + random.Next(0, 6), z + random.Next(0, 6)));
        }
        var left = Enumerable.Range(0, 200).Select(_ => Box()).ToArray();
        var right = Enumerable.Range(0, 120).Select(_ => Box()).ToArray();
        var expected = new List<(int, int)>();
        for (int a = 0; a < left.Length; a++)
            for (int b = 0; b < right.Length; b++)
                if (left[a].OverlapsOpen(right[b])) expected.Add((a, b));
        Assert.NotEmpty(expected);
        Assert.Equal(expected, MapWaterBoundsSweep.Cross(left, right));
        Assert.Equal(expected.Select(p => (p.Item2, p.Item1)).Order(), MapWaterBoundsSweep.Cross(right, left));
        Assert.Empty(MapWaterBoundsSweep.Cross(left, []));
        // A result cap equal to the overlap count admits the input, one less refuses it with no partial result.
        Assert.Equal(expected, MapWaterBoundsSweep.Cross(left, right, expected.Count)!);
        Assert.Null(MapWaterBoundsSweep.Cross(left, right, expected.Count - 1));
    }

    [Fact]
    public void BoundsSweep_ColumnChargesTouchingNeighboursOnly()
    {
        var bounds = Enumerable.Range(0, 4096).Select(z => MapWaterPolygons.Bounds.Of(P(0, z), P(1, z + 1))).ToArray();
        var budget = new MapWaterWorkBudget();
        Assert.Empty(MapWaterBoundsSweep.Pairs(bounds, touching: false, budget));
        Assert.InRange(budget.Charged, 1, 2 * 4096);
        Assert.Equal(4095, MapWaterBoundsSweep.Pairs(bounds, touching: true, new MapWaterWorkBudget()).Count());
    }

    [Theory]
    [InlineData(24, 0)]
    [InlineData(48, 0)]
    [InlineData(24, 40)]
    [InlineData(48, 40)]
    [InlineData(24, 51)]
    [InlineData(48, 51)]
    [Trait("Issue", "2417")]
    public void LatticeRingAvoidsWideSegmentTestsAsItGrows(int side, int exponent)
    {
        int[] divisors = [11, 13, 17, 19, 23, 29];
        MapExactXz Point(int i, int row)
        {
            if (exponent == 0) return new(new(i, 3), new(2 * i + row, 6));
            int d = divisors[i % divisors.Length];
            long scale = 1L << exponent;
            return new(new(i * scale * d + 1, d), new((2 * i + row) * scale * d + 1, d));
        }
        var along = Enumerable.Range(0, side);
        var corners = along.Select(i => Point(i, 0)).Concat(along.Reverse().Select(i => Point(i, 1))).ToArray();
        var ring = corners.Select(MapWideXz.From).ToArray();
        var budget = new MapWaterWorkBudget();
        Assert.True(MapWaterPolygons.IsSimple(corners, ring, budget, out int wideSegmentTests));
        Assert.True(budget.Charged > ring.Length);
        Assert.Equal(0, wideSegmentTests);
    }

    [Theory]
    [InlineData("CommonGrid", false)]
    [InlineData("CommonGrid", true)]
    [InlineData("PerVertex", false)]
    [InlineData("PerVertex", true)]
    [InlineData("PerVertex256", false)]
    [InlineData("PerVertex256", true)]
    [InlineData("Wide", false)]
    [InlineData("Wide", true)]
    [Trait("Issue", "2417")]
    public void RingSimplicityPreservesCrossingsAcrossRepresentations(string representation, bool crosses)
    {
        var domain = WaterFixtures.RingWithLateCrossing(representation, crosses);
        var corners = domain.Rings[0].Vertices.Select(domain.Frame.WorldXz).ToArray();
        var ring = corners.Select(MapWideXz.From).ToArray();
        var budget = new MapWaterWorkBudget();
        Assert.Equal(Enum.Parse<MapRingGrid.Representation>(representation),
            MapRingGrid.Prepare(corners, new MapRingGrid.Point[corners.Length + 1]));
        Assert.Equal(!crosses, MapWaterPolygons.IsSimple(corners, ring, budget, out int wideSegmentTests));
        Assert.Equal(representation == "Wide", wideSegmentTests != 0);
    }

    [Theory]
    [InlineData("PerVertex", false)]
    [InlineData("PerVertex", true)]
    [InlineData("PerVertex256", false)]
    [InlineData("PerVertex256", true)]
    [InlineData("Wide", false)]
    [InlineData("Wide", true)]
    [Trait("Issue", "2417")]
    public void RingSimplicityRejectsCornerContactsAndOverlappingEdges(string path, bool overlap)
    {
        var domain = WaterFixtures.RingWithBoundaryContact(path, overlap);
        var corners = domain.Rings[0].Vertices.Select(domain.Frame.WorldXz).ToArray();
        var ring = corners.Select(MapWideXz.From).ToArray();
        var budget = new MapWaterWorkBudget();
        var points = new MapRingGrid.Point[corners.Length + 1];
        Assert.Equal(Enum.Parse<MapRingGrid.Representation>(path), MapRingGrid.Prepare(corners, points));
        int contact = overlap ? 4 : 3;
        Assert.True(path is "PerVertex" or "PerVertex256"
            ? new MapRingRational.Edge(points[1], points[2]).Meets(points[contact], points[contact + 1], path == "PerVertex256")
            : MapWaterPolygons.SegmentsMeet(ring[1], ring[2], ring[contact], ring[contact + 1]));
        Assert.False(MapWaterPolygons.IsSimple(corners, ring, budget, out int wideTests));
        Assert.True(budget.Charged > 0);
        Assert.Equal(path == "Wide", wideTests > 0);
    }

    [Theory]
    [InlineData(false, false, "CommonGrid")]
    [InlineData(false, true, "PerVertex256")]
    [InlineData(true, false, "PerVertex")]
    [InlineData(true, true, "PerVertex256")]
    [Trait("Issue", "2417")]
    public void RingProjectionChecksTheIntegerRange(bool mixed, bool above, string path)
    {
        long limit = mixed ? (1L << 61) - 1 : long.MaxValue / 2;
        MapExactXz top = new(new(limit + (above ? 1 : 0), 1), new(limit, 1));
        MapExactXz[] corners = [default, new(top.X, default), top, mixed ? new(new(1, 3), new(1, 3)) : new(default, top.Z)];
        var ring = corners.Select(MapWideXz.From).ToArray();
        Assert.Equal(Enum.Parse<MapRingGrid.Representation>(path), MapRingGrid.Prepare(corners, new MapRingGrid.Point[corners.Length + 1]));
        Assert.True(MapWaterPolygons.IsSimple(corners, ring, new(), out _));
    }

    [Fact]
    public void Budget_RefusesOncePassed()
    {
        var budget = new MapWaterWorkBudget(2);
        budget.Charge(2);
        Assert.False(budget.Exhausted);
        Assert.Equal(budget.Limit, budget.Charged);
        var error = Assert.Throws<MapDocumentException>(() => budget.Charge(1));
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, error.Reason);
        Assert.Equal("WaterDomainPairChecks", error.Budget);
        Assert.Equal(3L, error.ActualCount);
        Assert.Equal(2L, error.Limit);
        Assert.True(budget.Exhausted);
        Assert.True(budget.Charged > budget.Limit);
        var control = new MapWaterWorkBudget(2);
        control.Charge(2);
        Assert.False(control.Exhausted);
    }
}
