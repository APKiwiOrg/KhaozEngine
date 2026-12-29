using System;
using System.Collections.Generic;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;

namespace KhaozEngine.Tests.TileWorld.Physics.Fixtures;

// The all-face solid scan and BigInteger geometry keep this independent of the production column proof.
internal static class ContactTerrainCorridorOracle
{
    internal static bool CertifyColumn(PhysicsNavDescentEvidence evidence, int x, int z,
        double lower, double upper, double bodyHeight, NavAreaFilter areas)
    {
        if (evidence.Coverage(x, z) != DescentCoverage.Complete) return false;
        var o = evidence.Options;
        double left = o.MinX + x * (double)o.CellSize, bottom = o.MinZ + z * (double)o.CellSize;
        var ground = new List<(int Face, List<ReferenceDescentPoint> Polygon)>();
        ReferenceDescentNumber total = default;
        string? source = null;
        ReferenceDescentNumber minimumBed = default; bool hasBed = false;
        foreach (var entry in evidence.Column(x, z))
        {
            var face = evidence.Face(entry.Face);
            if (!face.Analytic || face.Normal.Y <= 0) continue;
            if (!areas.Allows(entry.Areas)) return false;
            if (source is not null && source != face.Key.Source) return false;
            source = face.Key.Source;
            var clipped = ReferenceDescentGeometry.Cell(face.Points, left, bottom, o.CellSize);
            var area = ReferenceDescentGeometry.Area2(clipped);
            if (area.Sign == 0) continue;
            foreach (var p in clipped)
            {
                var y = ReferenceDescentGeometry.Height(face.Points, p);
                if (!hasBed || y < minimumBed) { minimumBed = y; hasBed = true; }
                if (y < new ReferenceDescentNumber(lower) || y > new ReferenceDescentNumber(upper)) return false;
            }
            foreach (var previous in ground)
                if (ReferenceDescentGeometry.Area2(ReferenceDescentGeometry.Overlap(clipped, previous.Polygon)).Sign > 0) return false;
            ground.Add((entry.Face, clipped));
            total += area;
        }
        if (!total.Equals(new ReferenceDescentNumber(2) * new ReferenceDescentNumber(o.CellSize) * new ReferenceDescentNumber(o.CellSize))) return false;
        foreach (var entry in evidence.Column(x, z))
        {
            var face = evidence.Face(entry.Face);
            if (face.Analytic) continue;
            if (face.Points.Length < 3) return false;
            if (face.Kind == PhysicsEvidenceKind.SolidPolygon)
            {
                double min = double.PositiveInfinity, max = double.NegativeInfinity;
                for (int f = 0; f < evidence.FaceCount; f++)
                {
                    var part = evidence.Face(f);
                    if (part.Kind != PhysicsEvidenceKind.SolidPolygon || part.Key.Source != face.Key.Source || part.Key.Address != face.Key.Address) continue;
                    foreach (var p in part.Points) { min = Math.Min(min, p.Y); max = Math.Max(max, p.Y); }
                }
                if (new ReferenceDescentNumber(max) < minimumBed) continue;
                if (min <= upper + bodyHeight && max >= lower) return false;
            }
            if (face.Normal.Y == 0)
            {
                double min = double.PositiveInfinity, max = double.NegativeInfinity;
                foreach (var p in face.Points) { min = Math.Min(min, p.Y); max = Math.Max(max, p.Y); }
                if (new ReferenceDescentNumber(max) >= minimumBed && min <= upper + bodyHeight && max >= lower) return false;
                continue;
            }
            var polygon = ReferenceDescentGeometry.Cell(face.Points, left, bottom, o.CellSize);
            foreach (var floor in ground)
            {
                var overlap = ReferenceDescentGeometry.Overlap(polygon, floor.Polygon);
                if (ReferenceDescentGeometry.Area2(overlap).Sign == 0) continue;
                var support = evidence.Face(floor.Face);
                if (Intersects(face, support, overlap, lower, upper + bodyHeight))
                    return false;
            }
        }
        return true;
    }

    static bool Intersects(DescentFace face, DescentFace support, List<ReferenceDescentPoint> overlap,
        double lower, double upper)
    {
        var obstacle = face.Points.ToArray();
        var bed = support.Points.ToArray();
        var low = new ReferenceDescentNumber(lower);
        var high = new ReferenceDescentNumber(upper);
        var clipped = ReferenceDescentGeometry.Clip(overlap, p =>
            ReferenceDescentGeometry.Height(obstacle, p) - ReferenceDescentGeometry.Height(bed, p));
        clipped = ReferenceDescentGeometry.Clip(clipped, p => ReferenceDescentGeometry.Height(obstacle, p) - low);
        clipped = ReferenceDescentGeometry.Clip(clipped, p => high - ReferenceDescentGeometry.Height(obstacle, p));
        return clipped.Count != 0;
    }
}
