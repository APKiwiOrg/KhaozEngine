using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Locomotion.Contacts;

/// <summary>Pairs represented geometry with authored geometry by position alone, never by an exported ID.</summary>
internal static class AuthoredGeometryMatch
{
    // Both cooks refuse geometry that drifts farther than this from its source.
    const double ReachMetres = 0.001;
    static readonly R ReachSquared = new R(1, 1000).Square();

    /// <summary>The first index of the nearest authored position within reach, or -1 when none or two tie.</summary>
    internal static int Nearest(V represented, IReadOnlyList<V> authored)
    {
        int best = -1;
        R least = ReachSquared;
        bool tie = false;
        for (int i = 0; i < authored.Count; i++)
        {
            R distance = (authored[i] - represented).LengthSquared;
            if (distance > least) continue;
            if (best >= 0 && distance == least)
            {
                tie |= authored[i] != authored[best];
                continue;
            }
            (best, least, tie) = (i, distance, false);
        }
        return tie ? -1 : best;
    }

    /// <summary>The authored points of a box or hull under the exact authored pose, in source order.</summary>
    internal static V[] WorldPoints(PhysicsShape shape, Pose pose)
    {
        M rotation = Real(pose.Orientation);
        V origin = V.From(pose.Position);
        return LocalPoints(shape).Select(point => rotation.Apply(point) + origin).ToArray();
    }

    internal static V[] LocalPoints(PhysicsShape shape) => shape switch
    {
        BoxShape box => Enumerable.Range(0, 8).Select(i => V.From(new(
            (i & 1) == 0 ? -box.HalfExtents.X : box.HalfExtents.X, (i & 2) == 0 ? -box.HalfExtents.Y : box.HalfExtents.Y,
            (i & 4) == 0 ? -box.HalfExtents.Z : box.HalfExtents.Z))).ToArray(),
        ConvexHullShape hull => hull.Points.Select(V.From).ToArray(),
        _ => [],
    };

    /// <summary>Each authored triangle and rotation whose corners the represented loop reaches in winding order.</summary>
    internal static IEnumerable<(int Triangle, int Rotation)> Triangles(V[] represented, IReadOnlyList<V[]> authored)
    {
        for (int triangle = 0; triangle < authored.Count; triangle++)
            for (int rotation = 0; rotation < 3; rotation++)
                if (Enumerable.Range(0, 3).All(corner => (authored[triangle][(corner + rotation) % 3] -
                        represented[corner]).LengthSquared <= ReachSquared))
                    yield return (triangle, rotation);
    }

    /// <summary>The authored tangents describing the same surface as <paramref name="represented"/>.</summary>
    internal static OracleTangent[] Tangents(OracleTangent represented, IReadOnlyList<OracleTangent> authored) =>
        authored.Where(candidate => Deviation(represented, candidate) <= ReachMetres).ToArray();

    /// <summary>How far two tangents' surfaces lie apart, infinite across different surface kinds.</summary>
    internal static double Deviation(OracleTangent a, OracleTangent b)
    {
        if (a.Surface != b.Surface) return double.PositiveInfinity;
        double radius = Math.Abs(a.Radius - b.Radius);
        OracleVector aTop = a.Centre + a.Axis * a.HalfLength, aBottom = a.Centre + a.Axis * -a.HalfLength;
        OracleVector bTop = b.Centre + b.Axis * b.HalfLength, bBottom = b.Centre + b.Axis * -b.HalfLength;
        double aligned = Math.Max((aTop - bTop).Length, (aBottom - bBottom).Length);
        return a.Surface switch
        {
            OracleSurface.CylinderTop => radius + (aTop - bTop).Length + (a.Axis - b.Axis).Length * a.Radius,
            OracleSurface.CylinderBottom => radius + (aBottom - bBottom).Length + (a.Axis - b.Axis).Length * a.Radius,
            _ => radius + Math.Min(aligned, Math.Max((aTop - bBottom).Length, (aBottom - bTop).Length)),
        };
    }
}
