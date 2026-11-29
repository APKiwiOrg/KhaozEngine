using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class PhysicsEvidenceGeometry
{
    internal static bool TryPoint(InstalledPoseOperator map, Vector3 local, out PhysicsEvidencePoint point)
    {
        FeaturePoint exact = map.Point(local, exactZeroProducts: true);
        point = default;
        if (!exact.X.IsExact || !exact.Y.IsExact || !exact.Z.IsExact) return false;
        point = new(exact.X.Value, exact.Y.Value, exact.Z.Value);
        return true;
    }

    internal static bool Touches(ReadOnlySpan<PhysicsEvidencePoint> vertices, Vector3 min, Vector3 max)
    {
        double x0 = double.PositiveInfinity, y0 = x0, z0 = x0;
        double x1 = double.NegativeInfinity, y1 = x1, z1 = x1;
        foreach (var p in vertices)
        { x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X); y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y); z0 = Math.Min(z0, p.Z); z1 = Math.Max(z1, p.Z); }
        return x0 <= max.X && x1 >= min.X && y0 <= max.Y && y1 >= min.Y && z0 <= max.Z && z1 >= min.Z;
    }

    internal static RayHit Ray(Vector3 origin, Vector3 direction, float distance, Vector3 normal, StaticHandle owner) =>
        new(distance, origin + direction * distance, normal, owner);
}
