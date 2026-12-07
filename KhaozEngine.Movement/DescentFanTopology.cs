using System;
using System.Collections.Generic;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>The rows of one geometric frame, so a fan is certified from represented or authored data and never both.</summary>
internal interface IDescentFanRows
{
    bool Analytic(int index);
    MovementSurfaceFeatureKey Key(int index);
    MovementSupportKey Owner(int index);
    ReadOnlySpan<PhysicsEvidencePoint> Points(int index);
}

/// <summary>Certifies that a fan is one non-overlapping surface joined through source-approved shared edges.</summary>
internal static class DescentFanTopology
{
    internal static bool IsCertified<TRows>(TRows rows, List<int> fan, IMovementAnalyticSupportSource source, DescentPoint axis)
        where TRows : struct, IDescentFanRows
    {
        if (fan.Count == 0) return false;
        foreach (int f in fan)
            if (!rows.Analytic(f) || rows.Owner(f) != rows.Owner(fan[0])) return false;

        // Every pair matters. Two later members can overlap without overlapping the first triangle.
        for (int i = 0; i < fan.Count; i++)
            for (int j = i + 1; j < fan.Count; j++)
                if (rows.Key(fan[i]) == rows.Key(fan[j]) || DescentGeometry.Area2(DescentGeometry.Overlap(
                    DescentGeometry.Project(rows.Points(fan[i])), DescentGeometry.Project(rows.Points(fan[j])))).Sign > 0) return false;

        var reached = new bool[fan.Count];
        reached[0] = true;
        int count = 1;
        bool changed;
        do
        {
            changed = false;
            for (int i = 0; i < fan.Count; i++)
            {
                if (!reached[i]) continue;
                for (int j = 0; j < fan.Count; j++)
                {
                    if (reached[j]) continue;
                    if (!source.AreAdjacent(rows.Key(fan[i]), rows.Key(fan[j])) ||
                        !SharedEdge(rows.Points(fan[i]), rows.Points(fan[j]), axis)) continue;
                    reached[j] = true; count++; changed = true;
                }
            }
        } while (changed && count < fan.Count);
        return count == fan.Count;
    }

    static bool SharedEdge(ReadOnlySpan<PhysicsEvidencePoint> a, ReadOnlySpan<PhysicsEvidencePoint> b, DescentPoint axis)
    {
        for (int i = 0; i < a.Length; i++)
            for (int j = 0; j < b.Length; j++)
                if (SharedSegment(a[i], a[(i + 1) % a.Length], b[j], b[(j + 1) % b.Length], axis)) return true;
        return false;
    }

    static bool SharedSegment(PhysicsEvidencePoint a, PhysicsEvidencePoint b, PhysicsEvidencePoint c, PhysicsEvidencePoint d,
        DescentPoint axis)
    {
        var x = new DescentNumber(b.X) - new DescentNumber(a.X);
        var z = new DescentNumber(b.Z) - new DescentNumber(a.Z);
        var y = new DescentNumber(b.Y) - new DescentNumber(a.Y);
        if (x.Sign == 0 && z.Sign == 0) return false;
        bool OnLine(PhysicsEvidencePoint p)
        {
            var px = new DescentNumber(p.X) - new DescentNumber(a.X);
            var pz = new DescentNumber(p.Z) - new DescentNumber(a.Z);
            var py = new DescentNumber(p.Y) - new DescentNumber(a.Y);
            return (x * pz - z * px).Sign == 0 &&
                (x.Sign != 0 ? x * py - y * px : z * py - y * pz).Sign == 0;
        }
        if (!OnLine(c) || !OnLine(d)) return false;
        var av = new DescentNumber(x.Sign != 0 ? a.X : a.Z); var bv = new DescentNumber(x.Sign != 0 ? b.X : b.Z);
        var cv = new DescentNumber(x.Sign != 0 ? c.X : c.Z); var dv = new DescentNumber(x.Sign != 0 ? d.X : d.Z);
        var start = Max(Min(av, bv), Min(cv, dv)); var end = Min(Max(av, bv), Max(cv, dv));
        var at = x.Sign != 0 ? axis.X : axis.Z;
        var px = axis.X - new DescentNumber(a.X);
        var pz = axis.Z - new DescentNumber(a.Z);
        return start < end && start <= at && at <= end && (x * pz - z * px).Sign == 0;
    }
    static DescentNumber Min(DescentNumber a, DescentNumber b) => a < b ? a : b;
    static DescentNumber Max(DescentNumber a, DescentNumber b) => a > b ? a : b;
}
