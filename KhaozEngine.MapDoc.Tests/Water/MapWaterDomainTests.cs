using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Water;

public class MapWaterDomainTests
{
    static readonly MapLatticeFrame Up = new(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);
    static MapExactXz Xz(float x, float z) => new(MapExactValue.FromSingle(x), MapExactValue.FromSingle(z));
    static MapWaterDomain Rects(MapLatticeFrame frame, params MapWaterRect[] rects) =>
        MapWaterDomain.Compile(new(frame, rects, Array.Empty<MapWaterRing>()));
    static MapWaterRing Lattice(params (long X, long Z)[] points) =>
        new(points.Select(p => MapLatticeAddress.Corner(p.X, p.Z)).ToArray());
    static MapWaterDomain Ring(params (long X, long Z)[] points) =>
        MapWaterDomain.Compile(new(Up, Array.Empty<MapWaterRect>(), new[] { Lattice(points) }));

    [Fact]
    public void Rect_OwnsMinimumAndExcludesMaximum_IncludingNegativeZ()
    {
        // Lattice rows 3 to 7 run toward negative Z, so the world rectangle is x [2, 5) by z [-7, -3).
        MapWaterDomain d = Rects(MapLatticeFrame.ImportedMetreCentimetre, new MapWaterRect(2, 3, 5, 7));
        Assert.True(d.Contains(Xz(2, -7)));
        Assert.True(d.Contains(Xz(2, -5)));
        Assert.True(d.Contains(Xz(4.5f, -3.5f)));
        Assert.False(d.Contains(Xz(5, -7)));
        Assert.False(d.Contains(Xz(2, -3)));
        Assert.False(d.Contains(Xz(3, -3)));
    }

    [Fact]
    public void Polygon_NormalizesWindingAndOwnsEdgesByDirection()
    {
        MapWaterDomain clockwiseSquare = Ring((0, 0), (0, 4), (4, 4), (4, 0));
        MapWaterDomain lower = Ring((0, 0), (4, 0), (0, 4));
        MapWaterDomain upper = Ring((4, 0), (4, 4), (0, 4));
        foreach (var (x, z, inside) in new[] { (0f, 0f, true), (2f, 0f, true), (0f, 2f, true), (4f, 0f, false), (0f, 4f, false), (4f, 2f, false), (2f, 4f, false) })
            Assert.Equal(inside, clockwiseSquare.Contains(Xz(x, z)));
        Assert.False(lower.Contains(Xz(2, 2)));
        Assert.True(upper.Contains(Xz(2, 2)));
        Assert.True(lower.Contains(Xz(0, 0)));
        Assert.False(lower.Contains(Xz(4, 0)));
        Assert.False(upper.Contains(Xz(4, 0)));
    }

    [Fact]
    public void AdjacentPieces_OwnASharedSeamOnce()
    {
        var pieces = new[] { Ring((0, 0), (4, 0), (0, 4)), Ring((4, 0), (4, 4), (0, 4)), Rects(Up, new MapWaterRect(4, 0, 8, 4)) };
        for (int qx = 0; qx < 32; qx++)
            for (int qz = 0; qz < 16; qz++)
                Assert.Equal(1, pieces.Count(d => d.Contains(Xz(qx / 4f, qz / 4f))));
    }

    [Fact]
    public void ReflexCorner_IsOwnedOnceByAnLAndTheSquareInItsNotch()
    {
        MapWaterDomain l = Ring((0, 0), (4, 0), (4, 4), (2, 4), (2, 2), (0, 2));
        MapWaterDomain notch = Rects(Up, new MapWaterRect(0, 2, 2, 4));
        Assert.True(l.Contains(Xz(2, 2)));
        Assert.False(notch.Contains(Xz(2, 2)));
    }

    [Fact]
    public void Tiling_OwnsEveryLatticePointOnce_IncludingReflexCornersAndTJunctions()
    {
        // Three L rings, each with the rect that fills its notch, put reflex corners whose incoming edge owns, whose
        // outgoing edge owns, and where neither does. The rects at x 4 to 8 meet L2's west edge at (8, 2) and L1's east
        // edge at (4, 2), two T-junctions. Together they tile x [0, 16) by z [0, 4).
        MapWaterDomain d = MapWaterDomain.Compile(new(Up,
            new[] { new MapWaterRect(0, 2, 2, 4), new MapWaterRect(4, 0, 8, 2), new MapWaterRect(4, 2, 8, 4), new MapWaterRect(10, 2, 12, 4), new MapWaterRect(14, 0, 16, 2) },
            new[]
            {
                Lattice((0, 0), (4, 0), (4, 4), (2, 4), (2, 2), (0, 2)),
                Lattice((8, 0), (12, 0), (12, 2), (10, 2), (10, 4), (8, 4)),
                Lattice((12, 0), (14, 0), (14, 2), (16, 2), (16, 4), (12, 4)),
            }));
        Assert.Empty(d.OverlappingPieces(new MapWaterWorkBudget()));
        for (int qx = -4; qx <= 68; qx++)
            for (int qz = -4; qz <= 20; qz++)
            {
                MapExactXz p = Xz(qx / 4f, qz / 4f);
                int owners = Enumerable.Range(0, d.Pieces.Count).Count(i => d.PieceContains(i, p));
                Assert.Equal(qx >= 0 && qx < 64 && qz >= 0 && qz < 16 ? 1 : 0, owners);
            }
    }

    [Fact]
    public void PieceContains_RangeChecksThePiece()
    {
        MapWaterDomain d = Rects(Up, new MapWaterRect(0, 0, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => d.PieceContains(1, Xz(0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => d.PieceContains(-1, Xz(0, 0)));
    }

    [Fact]
    public void Overlap_NonConvexRing_TestsItsTriangles()
    {
        MapWaterDomain l = Ring((0, 0), (4, 0), (4, 4), (2, 4), (2, 2), (0, 2));
        Assert.False(MapWaterDomain.OverlapsPositively(l, Rects(Up, new MapWaterRect(0, 2, 2, 4))));
        Assert.True(MapWaterDomain.OverlapsPositively(l, Rects(Up, new MapWaterRect(1, 1, 3, 3))));
        Assert.True(MapWaterDomain.OverlapsPositively(Rects(Up, new MapWaterRect(1, 2, 3, 4)), l));
    }

    [Fact]
    public void Overlap_RefusesPositiveAreaAndAllowsTouching()
    {
        MapWaterDomain a = Rects(Up, new MapWaterRect(0, 0, 4, 4));
        Assert.False(MapWaterDomain.OverlapsPositively(a, Rects(Up, new MapWaterRect(4, 0, 8, 4))));
        Assert.False(MapWaterDomain.OverlapsPositively(a, Rects(Up, new MapWaterRect(4, 4, 8, 8))));
        Assert.True(MapWaterDomain.OverlapsPositively(a, Rects(Up, new MapWaterRect(3, 0, 5, 4))));
        Assert.True(MapWaterDomain.OverlapsPositively(a, Rects(Up, new MapWaterRect(0, 0, 4, 4))));
        Assert.True(MapWaterDomain.OverlapsPositively(a, Rects(Up, new MapWaterRect(1, 1, 2, 2))));
        Assert.False(MapWaterDomain.OverlapsPositively(Ring((0, 0), (4, 0), (0, 4)), Ring((4, 0), (4, 4), (0, 4))));
        Assert.True(MapWaterDomain.OverlapsPositively(Ring((0, 0), (4, 0), (0, 4)), Rects(Up, new MapWaterRect(1, 1, 3, 3))));
    }

    [Fact]
    public void Placement_TransformsOnceUnderYawAndScale()
    {
        var placement = new MapWaterPlacement(new Vector3(10.23f, 5f, -3.17f), 1.2270468473434448f, 1.137f);
        MapWaterDomain d = MapWaterDomain.Compile(new(Up, new[] { new MapWaterRect(0, 0, 2, 1) }, Array.Empty<MapWaterRing>()), placement);
        // The correctly rounded half-yaw cosine is one binary32 ULP below the macOS platform result.
        MapExactXz[] corners =
        {
            Xz(10.2299995f, -3.17000008f),
            Xz(10.9963818f, -5.31096554f),
            Xz(12.066865f, -4.92777443f),
            Xz(11.3004818f, -2.78680897f),
        };
        Assert.Equal(corners.Order(), d.Pieces.Single().Ring.Order());
        Assert.True(d.Contains(Xz(11.1484318f, -4.04888725f)));
        Assert.Equal(5f + 1.137f * 0.5f, placement.SurfaceY(0.5f));
    }

    [Theory]
    [InlineData(0.371f, 1e-20f)]
    [InlineData(0f, 3e38f)]
    public void Placement_WithUnrepresentableCorners_Refuses(float yaw, float scale)
    {
        var placement = new MapWaterPlacement(Vector3.Zero, yaw, scale);
        var domain = new MapWaterDomainDoc(Up, new[] { new MapWaterRect(0, 0, 2, 1) }, Array.Empty<MapWaterRing>());
        var rects = domain.Rects.ToArray();
        var error = Assert.Throws<MapDocumentException>(() => MapWaterDomain.Compile(domain, placement));
        Assert.Equal(MapDocumentRefusal.GeometryNotRepresentable, error.Reason);
        Assert.Equal("rect", error.SubjectKind);
        Assert.Equal(0, error.Index);
        Assert.Equal(rects, domain.Rects);
        Assert.NotEmpty(MapWaterDomain.Compile(domain, placement with { Scale = 1 }).Pieces);
    }

    [Fact]
    public void SplitAtHeight_NearThirtyTwoKilometres_KeepsExactArea()
    {
        static MapWideRational Q(long n, long d) => MapWideRational.From(new MapExactValue(n, d));
        var a = new MapWidePoint(Q(32000 * 61 + 1, 61), Q(-2, 5), Q(1, 61));
        var b = new MapWidePoint(Q(32001 * 63 + 1, 63), Q(-3, 10), Q(1, 63));
        var c = new MapWidePoint(Q(32000 * 59 + 1, 59), Q(-1, 5), Q(58, 59));
        MapWideRational surface = MapWideRational.From(MapExactValue.FromSingle(-0.37f));
        var (above, rest) = MapWaterPolygons.SplitAtHeight(new[] { a, b, c }, surface);
        Assert.Equal(WaterFixtures.WideArea(a, b, c), WaterFixtures.WideArea(above).Add(WaterFixtures.WideArea(rest)));
        Assert.All(above.Concat(rest).SelectMany(p => p), p => Assert.True(p.X.TryNarrow(out _) && p.Z.TryNarrow(out _)));
        Assert.Contains(above.SelectMany(p => p), p => p.Y.CompareTo(surface) == 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Validation_ColumnOfOneCellRects_ChargesLinearWork(bool descending)
    {
        var budget = new MapWaterWorkBudget();
        var errors = new List<string>();
        MapWaterValidation.Validate(WithOceanColumn(4096, descending), errors, budget);
        Assert.Empty(errors);
        Assert.InRange(budget.Charged, 0, 4 * 4096);
    }

    [Fact]
    public void Validation_OverBudget_RefusesNamingTheBody()
    {
        var errors = new List<string>();
        MapWaterValidation.Validate(WithOceanColumn(64, descending: true), errors, new MapWaterWorkBudget(8));
        string error = Assert.Single(errors);
        foreach (string value in new[] { "ocean", "8" })
            Assert.Matches(@"(?<![\p{L}\p{N}_.\-])" + Regex.Escape(value) + @"(?![\p{L}\p{N}_\-]|\.[\p{L}\p{N}])", error);
    }

    [Fact]
    public void Budget_DefaultsToTheNamedPairCheckLimit()
    {
        Assert.Equal(16_777_216L, MapWaterDomain.MaxPairChecks);
        Assert.Equal(MapWaterDomain.MaxPairChecks, new MapWaterWorkBudget().Limit);
    }

    [Fact]
    public void BodiesInDifferentSpaces_MayShareXz() =>
        Assert.Empty(MapDocumentValidator.Validate(WaterFixtures.OceanOverCaves(), MapDocRegistry.CreateDefault()));

    /// <summary>The ocean as a column of one-cell rects. Its frame runs rows toward negative Z, so in descending row
    /// order each rect touches the one swept before it, which the sweep examines and charges.</summary>
    static MapDocument WithOceanColumn(int cells, bool descending)
    {
        MapDocument doc = WaterFixtures.OceanOverCaves();
        List<MapWaterBodyDoc> bodies = doc.Water!.Bodies;
        int ocean = bodies.FindIndex(b => b.Id == "ocean");
        MapWaterRect[] column = Enumerable.Range(0, cells).Select(i => descending ? cells - 1 - i : i)
            .Select(z => new MapWaterRect(0, z, 1, z + 1)).ToArray();
        bodies[ocean] = bodies[ocean] with { Domain = bodies[ocean].Domain with { Rects = column } };
        return doc;
    }
}
