using System;
using System.Collections.Generic;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

internal struct ContactTerrainColumnObstacles
{
    readonly record struct Interval(double Minimum, double Maximum)
    {
        internal bool Intersects(double lower, double upper) => Minimum <= upper && Maximum >= lower;
    }

    readonly record struct Overlap(DescentFace Obstacle, DescentFace Floor, List<DescentPoint> Polygon)
    {
        internal bool Intersects(double lower, double upper) =>
            DescentObstruction.Intersects(Obstacle.Points, Floor.Points, Polygon, lower, upper);
    }

    List<Interval>? _intervals;
    List<Overlap>? _overlaps;

    internal readonly bool Allows(double lower, double upper)
    {
        if (_intervals is not null)
            foreach (var interval in _intervals)
                if (interval.Intersects(lower, upper)) return false;
        if (_overlaps is not null)
            foreach (var overlap in _overlaps)
                if (overlap.Intersects(lower, upper)) return false;
        return true;
    }

    internal bool Certify(PhysicsNavDescentEvidence evidence, ReadOnlySpan<DescentColumnFace> column,
        List<ContactTerrainColumn.Floor> floors, double left, double bottom, DescentNumber minimumBed,
        double lower, double upper, bool retain)
    {
        foreach (var entry in column)
        {
            var face = evidence.Face(entry.Face);
            if (face.Analytic) continue;
            var points = face.Points;
            if (points.Length < 3) return false;
            if (face.Kind == PhysicsEvidenceKind.SolidPolygon)
            {
                var solid = evidence.SolidInterval(entry.Face);
                if (new DescentNumber(solid.Maximum) < minimumBed) continue;
                if (!Add(new(solid.Minimum, solid.Maximum), lower, upper, retain)) return false;
            }
            if (face.Normal.Y == 0)
            {
                double minimum = double.PositiveInfinity, maximum = double.NegativeInfinity;
                foreach (var point in points)
                {
                    minimum = Math.Min(minimum, point.Y);
                    maximum = Math.Max(maximum, point.Y);
                }
                if (new DescentNumber(maximum) >= minimumBed && !Add(new(minimum, maximum), lower, upper, retain)) return false;
                continue;
            }
            var polygon = DescentGeometry.Cell(points, left, bottom, evidence.Options.CellSize);
            foreach (var floor in floors)
            {
                var overlap = DescentGeometry.Overlap(polygon, floor.Polygon);
                if (DescentGeometry.Area2(overlap).Sign == 0) continue;
                var contact = new Overlap(face, evidence.Face(floor.Face), overlap);
                if (contact.Intersects(lower, upper)) return false;
                if (retain) (_overlaps ??= []).Add(contact);
            }
        }
        return true;
    }

    bool Add(Interval interval, double lower, double upper, bool retain)
    {
        if (interval.Intersects(lower, upper)) return false;
        if (retain) (_intervals ??= []).Add(interval);
        return true;
    }
}
