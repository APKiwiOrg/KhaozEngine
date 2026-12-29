using System;
using System.Collections.Generic;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

internal sealed class ContactTerrainColumn(List<ContactTerrainColumn.Floor> floors, ContactTerrainColumnObstacles obstacles)
{
    internal readonly record struct Floor(int Face, List<DescentPoint> Polygon, DescentNumber[] Heights,
        DescentNumber Minimum, DescentNumber Maximum)
    {
        internal bool Allows(DescentNumber lower, DescentNumber upper, ContactTerrainHeightBand? band) =>
            lower <= Minimum && Maximum <= upper || band?.Allows(Polygon, Heights, lower, upper) == true;
    }

    internal bool Allows(double lower, double upper, double bodyHeight, ContactTerrainHeightBand band)
    {
        var low = new DescentNumber(lower);
        var high = new DescentNumber(upper);
        foreach (var floor in floors)
            if (!floor.Allows(low, high, band)) return false;
        return obstacles.Allows(lower, upper + bodyHeight);
    }

    internal static bool Certify(PhysicsNavDescentEvidence evidence, int x, int z,
        double lower, double upper, double bodyHeight, NavAreaFilter areas, ContactTerrainHeightBand? band,
        ContactTerrainColumnCache? cache)
    {
        if (evidence.Coverage(x, z) != DescentCoverage.Complete) return false;
        var o = evidence.Options;
        double left = o.MinX + x * (double)o.CellSize, bottom = o.MinZ + z * (double)o.CellSize;
        var column = evidence.Column(x, z);
        var floors = new List<Floor>(Math.Min(column.Length, 2));
        DescentNumber total = default, minimumBed = default;
        string? source = null;
        foreach (var entry in column)
        {
            var face = evidence.Face(entry.Face);
            if (!face.Analytic || face.Normal.Y <= 0) continue;
            if (!areas.Allows(entry.Areas)) return false;
            if (source is not null && source != face.Key.Source) return false;
            source = face.Key.Source;
            var clipped = DescentGeometry.Cell(face.Points, left, bottom, o.CellSize, out var area);
            if (area.Sign == 0) continue;
            var floor = MeasureFloor(face.Points, entry.Face, clipped);
            if (!floor.Allows(new(lower), new(upper), band)) return false;
            foreach (var previous in floors)
                if (DescentGeometry.Area2(DescentGeometry.Overlap(clipped, previous.Polygon)).Sign > 0) return false;
            if (floors.Count == 0 || floor.Minimum < minimumBed) minimumBed = floor.Minimum;
            floors.Add(floor);
            total += area;
        }
        var size = new DescentNumber(o.CellSize);
        if (!total.Equals(new DescentNumber(2) * size * size)) return false;

        var obstacles = new ContactTerrainColumnObstacles(cache?.ObstacleLimit ?? -1);
        if (!obstacles.Certify(evidence, column, floors, left, bottom, minimumBed, lower, upper + bodyHeight)) return false;
        if (cache is not null && obstacles.RetainedCount is { } obstacleCount)
            cache.Store(x, z, new(floors, obstacles), obstacleCount);
        return true;
    }

    static Floor MeasureFloor(ReadOnlySpan<PhysicsEvidencePoint> points, int face, List<DescentPoint> polygon)
    {
        var plane = new DescentHeightPlane(points);
        var heights = new DescentNumber[polygon.Count];
        var minimum = heights[0] = plane.At(polygon[0]);
        var maximum = minimum;
        for (int i = 1; i < polygon.Count; i++)
        {
            var height = heights[i] = plane.At(polygon[i]);
            if (height < minimum) minimum = height;
            if (height > maximum) maximum = height;
        }
        return new(face, polygon, heights, minimum, maximum);
    }
}
