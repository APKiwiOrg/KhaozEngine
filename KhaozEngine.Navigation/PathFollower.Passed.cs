using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Navigation;

public sealed partial class PathFollower
{
    // Float steps of slack beside AcceptRadius on the lateral test. At 128 to 192 m one float step is about
    // 1.5e-5 m, above a strict 1e-5 m radius, so a body on the line would otherwise miss by rounding alone.
    const double PassedLateralFloatSteps = 4d;

    /// <summary>Whether the feet have passed a collinear waypoint, within the accept radius and four float steps of
    /// the line to its successor.</summary>
    bool PassedWaypoint(int index, Vector2 feetXz)
    {
        if (!_path!.IsCollinearPassThrough(index))
            return false;

        IReadOnlyList<NavWaypoint> waypoints = _path.Waypoints;
        NavWaypoint waypoint = waypoints[index];
        Vector2 w = waypoint.Position;
        Vector2 n = waypoints[index + 1].Position;
        double dx = (double)n.X - w.X;
        double dz = (double)n.Y - w.Y;
        double px = (double)feetXz.X - w.X;
        double pz = (double)feetXz.Y - w.Y;
        if (px * dx + pz * dz < 0d)
            return false;

        double lateral = Math.Abs(px * dz - pz * dx) / Math.Sqrt(dx * dx + dz * dz);
        float m = MathF.Max(MaxAbs(w), MathF.Max(MaxAbs(n), MaxAbs(feetXz)));
        double u = (double)FloatUlp.Up(m) - m;
        return lateral <= _config.AcceptRadius + PassedLateralFloatSteps * u;
    }

    static float MaxAbs(Vector2 v) => MathF.Max(MathF.Abs(v.X), MathF.Abs(v.Y));
}
