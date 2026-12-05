using System;
using System.Collections.Generic;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>Certifies the authored segment from the represented witness's corresponding point to the ray axis.</summary>
internal static class DescentAuthoredPath
{
    private readonly record struct PathFace(int Index, DescentNumber Start, DescentNumber End);

    internal static bool Reaches(DescentFace[] faces, PhysicsEvidencePoint[]?[] authored, ReadOnlySpan<int> candidates,
        IMovementAnalyticSupportSource source, DescentPoint axis, int witness, int canonical)
    {
        var origin = faces[witness];
        if (authored[witness] is not { } correspondence ||
            !TryMap(origin.Points, correspondence, axis, origin.AuthoredDriftMetres, out var start)) return false;

        var intervals = new List<PathFace>();
        var times = new List<DescentNumber>();
        int seed = -1;
        foreach (int index in candidates)
        {
            var face = faces[index];
            if (!face.Analytic || face.Normal.Y <= 0 || face.CanonicalOwner != origin.CanonicalOwner ||
                !TryClip(DescentIncidentFan.Points(faces, authored, index), start, axis, out var enter, out var exit)) continue;
            if (index == witness) seed = intervals.Count;
            intervals.Add(new(index, enter, exit));
            times.Add(enter);
            times.Add(exit);
        }
        var one = new DescentNumber(1);
        if (seed < 0 || intervals[seed].Start.Sign != 0) return false;
        times.Add(one);
        times.Sort();

        var reached = new bool[intervals.Count];
        reached[seed] = true;
        var fan = new List<int>();
        for (int time = 0; time < times.Count; time++)
        {
            var t = times[time];
            if (time > 0 && t.Equals(times[time - 1])) continue;
            var point = DescentPoint.Mix(start, axis, t);
            DescentNumber? height = null;
            for (int i = 0; i < intervals.Count; i++)
                if (reached[i] && intervals[i].End >= t)
                {
                    height = DescentGeometry.Height(DescentIncidentFan.Points(faces, authored, intervals[i].Index), point);
                    break;
                }
            if (height is not { } expected) return false;

            fan.Clear();
            for (int i = 0; i < intervals.Count; i++)
            {
                var interval = intervals[i];
                bool present = interval.Start <= t && interval.End >= t &&
                    DescentGeometry.Height(DescentIncidentFan.Points(faces, authored, interval.Index), point).Equals(expected);
                if (reached[i] && interval.End >= t && !present) return false;
                reached[i] = present;
                if (present) fan.Add(interval.Index);
            }
            if (!DescentIncidentFan.IsCertified(faces, fan, source, point, authored)) return false;
        }
        return fan.Contains(canonical);
    }

    private static bool TryMap(ReadOnlySpan<PhysicsEvidencePoint> represented, ReadOnlySpan<PhysicsEvidencePoint> authored,
        DescentPoint axis, float drift, out DescentPoint mapped)
    {
        mapped = default;
        var a = Project(represented[0]);
        var b = Project(represented[1]);
        var c = Project(represented[2]);
        var area = DescentGeometry.Cross(a, b, c);
        if (area.Sign == 0) return false;
        var wa = DescentGeometry.Cross(b, c, axis) / area;
        var wb = DescentGeometry.Cross(c, a, axis) / area;
        var wc = DescentGeometry.Cross(a, b, axis) / area;
        if (wa.Sign < 0 || wb.Sign < 0 || wc.Sign < 0) return false;
        var first = Project(authored[0]);
        var second = Project(authored[1]);
        var third = Project(authored[2]);
        mapped = new(first.X * wa + second.X * wb + third.X * wc,
            first.Z * wa + second.Z * wb + third.Z * wc);
        var dx = mapped.X - axis.X;
        var dz = mapped.Z - axis.Z;
        var limit = new DescentNumber(drift);
        return dx * dx + dz * dz <= limit * limit;
    }

    private static bool TryClip(ReadOnlySpan<PhysicsEvidencePoint> points, DescentPoint start, DescentPoint end,
        out DescentNumber enter, out DescentNumber exit)
    {
        enter = default;
        exit = new(1);
        var polygon = DescentGeometry.Project(points);
        int winding = DescentGeometry.Cross(polygon[0], polygon[1], polygon[2]).Sign;
        if (winding == 0) return false;
        for (int i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            var from = DescentGeometry.Cross(a, b, start);
            var to = DescentGeometry.Cross(a, b, end);
            bool fromOutside = from.Sign * winding < 0;
            bool toOutside = to.Sign * winding < 0;
            if (fromOutside && toOutside) return false;
            if (fromOutside == toOutside) continue;
            var t = from / (from - to);
            if (fromOutside && t > enter) enter = t;
            if (toOutside && t < exit) exit = t;
            if (enter > exit) return false;
        }
        return true;
    }

    private static DescentPoint Project(PhysicsEvidencePoint point) => new(point.X, point.Z);
}
