using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

public class DescentCellParityTests
{
    [Fact]
    [Trait("Issue", "2441")]
    public void ExteriorRejectionKeepsFacesTouchingTheClosedBorder()
    {
        PhysicsEvidencePoint[] touching = [new(-1, 0, 0), new(0, 1, 0), new(0, 1, 1)];
        PhysicsEvidencePoint[] exterior = [new(-1.25, 0, 0), new(-0.25, 1, 0), new(-0.25, 1, 1)];
        var edge = DescentGeometry.Cell(touching, 0, 0, 1);
        var reference = ReferenceDescentGeometry.Cell(touching, 0, 0, 1);
        Assert.NotEmpty(reference);
        CheckPolygon(reference, edge, allowRotation: false);
        Assert.Equal(0, DescentGeometry.Area2(edge).Sign);
        Assert.Empty(ReferenceDescentGeometry.Cell(exterior, 0, 0, 1));
        Assert.Empty(DescentGeometry.Cell(exterior, 0, 0, 1));
    }

    [Fact]
    [Trait("Issue", "2441")]
    public void AxisClippingKeepsExactVerticesAndOrderAcrossSyntheticFaces()
    {
        double tiny = BitConverter.Int64BitsToDouble(1);
        double huge = Math.ScaleB(1, 56);
        Check([new(-1, 0, 0), new(0, 1, 0), new(1, 2, 1)], 0, 0, 1);
        Check([new(0, 0, 0), new(1, 1, 0), new(1, 2, 1)], 0, 0, 1);
        Check([new(1, 0, 1), new(1, 1, 0), new(0, 2, 0)], 0, 0, 1);
        Check([new(-1, 0, 0), new(0, 0, 0.5), new(1, 0, 1)], 0, 0, 1);
        Check([new(-tiny, 0, 0.25), new(0.75, 1, 0.25), new(0.25, 2, 0.75)], 0, 0, 1);
        Check([new(huge - 8, 0, -1), new(huge + 16, 1, 0), new(huge - 8, 2, 1)], huge, 0, 0.5);
        Check([new(-1, 0, huge - 8), new(0, 1, huge + 16), new(1, 2, huge - 8)], 0, huge, 0.5);
        Check([new(Math.BitDecrement(1), 0, 0), new(1, 1, 1), new(Math.BitIncrement(1), 2, 0)], 0.75, 0, 0.5);

        var random = new Random(2441);
        for (int i = 0; i < 2048; i++)
            Check([Point(), Point(), Point()], Coordinate(), Coordinate(), random.Next(1, 17) / 4.0);

        double Coordinate() => random.Next(-32, 33) / 4.0;
        PhysicsEvidencePoint Point() => new(Coordinate(), Coordinate(), Coordinate());
    }

    [Fact]
    [Trait("Issue", "2441")]
    public void InteriorCellKeepsWindingAreaHeightsAndHeightBandVerdicts()
    {
        PhysicsEvidencePoint[] triangle = [new(-3, -3, -3), new(5, 5, -3), new(-3, -3, 5)];
        CheckInterior(triangle);
        Array.Reverse(triangle);
        CheckInterior(triangle);
        Check([new(3, 3, -3), new(-3, -3, 3.25), new(-3, -3, -3)], 0, 0, 0.5);
    }

    [Fact]
    [Trait("Issue", "2441")]
    public void PreparedPlaneRetainsExactHeightsAndDegenerateRefusal()
    {
        CheckPlane([new(0.125, 8, 0.25), new(1.25, -3, 0.375), new(0.5, 2, 1.125)], 0.375, 0.625);
        double tiny = BitConverter.Int64BitsToDouble(1);
        CheckPlane([new(0, tiny, 0), new(1, -tiny, 0), new(0, 0, 1)], 0.625, 0.125);
        double huge = Math.ScaleB(1, 56);
        CheckPlane([new(huge - 8, double.MaxValue, 0), new(huge + 16, -double.MaxValue, 1), new(huge, 4, 2)], huge, 0.625);
        PhysicsEvidencePoint[] degenerate = [new(0, 0, 0), new(1, 2, 1), new(2, 4, 2)];
        Assert.Throws<DivideByZeroException>(() => ReferenceDescentGeometry.Height(degenerate, new(0, 0)));
        Assert.Throws<DivideByZeroException>(() => new DescentHeightPlane(degenerate));

        static void CheckPlane(PhysicsEvidencePoint[] points, double x, double z)
        {
            var expected = ReferenceDescentGeometry.Height(points, new(x, z));
            var plane = new DescentHeightPlane(points);
            Assert.Equal(Exact(expected), plane.At(new(x, z)));
        }
    }

    static void Check(PhysicsEvidencePoint[] triangle, double x, double z, double size)
    {
        var reference = ReferenceDescentGeometry.Cell(triangle, x, z, size);
        var polygon = DescentGeometry.Cell(triangle, x, z, size);
        CheckPolygon(reference, polygon, allowRotation: false);
        var proof = DescentGeometry.Cell(triangle, x, z, size, out var area);
        CheckPolygon(reference, proof, allowRotation: true);
        var expectedArea = ReferenceDescentGeometry.Area2(reference);
        Assert.Equal(Exact(expectedArea), area);
        if (expectedArea.Sign != 0)
        {
            var plane = new DescentHeightPlane(triangle);
            foreach (var point in reference)
            {
                var actualPoint = new DescentPoint(Exact(point.X), Exact(point.Z));
                Assert.Equal(Exact(ReferenceDescentGeometry.Height(triangle, point)), plane.At(actualPoint));
            }
        }
    }

    static void CheckInterior(PhysicsEvidencePoint[] triangle)
    {
        var reference = ReferenceDescentGeometry.Cell(triangle, 0, 0, 0.5);
        var actual = DescentGeometry.Cell(triangle, 0, 0, 0.5, out var area);
        Assert.Equal(4, reference.Count);
        CheckPolygon(reference, actual, allowRotation: true);
        Assert.Equal(Exact(ReferenceDescentGeometry.Area2(reference)), area);

        var plane = new DescentHeightPlane(triangle);
        var actualHeights = new DescentNumber[actual.Count];
        var before = new List<DescentPoint>(reference.Count);
        var beforeHeights = new DescentNumber[reference.Count];
        for (int i = 0; i < reference.Count; i++)
        {
            var point = reference[i];
            before.Add(new(Exact(point.X), Exact(point.Z)));
            beforeHeights[i] = Exact(ReferenceDescentGeometry.Height(triangle, point));
            actualHeights[i] = plane.At(actual[i]);
        }
        var band = new ContactTerrainHeightBand(new(0, 0, 0.125f), new(0.5f, 0, 0.125f), 0.125);
        Assert.True(band.Allows(before, beforeHeights, new(-1), new(0.5)));
        Assert.False(band.Allows(before, beforeHeights, new(-1), new(0.25)));
        Assert.True(band.Allows(actual, actualHeights, new(-1), new(0.5)));
        Assert.False(band.Allows(actual, actualHeights, new(-1), new(0.25)));
    }

    static void CheckPolygon(List<ReferenceDescentPoint> expected, List<DescentPoint> actual, bool allowRotation)
    {
        Assert.Equal(expected.Count, actual.Count);
        var vertices = expected.ConvertAll(p => new DescentPoint(Exact(p.X), Exact(p.Z)));
        if (!allowRotation || vertices.Count == 0)
        {
            Assert.Equal(vertices, actual);
            return;
        }

        Assert.Contains(Enumerable.Range(0, vertices.Count), offset =>
        {
            for (int i = 0; i < vertices.Count; i++)
                if (vertices[(offset + i) % vertices.Count] != actual[i]) return false;
            return true;
        });
    }

    static DescentNumber Exact(ReferenceDescentNumber value) => new(value.Numerator, value.Denominator);
}
