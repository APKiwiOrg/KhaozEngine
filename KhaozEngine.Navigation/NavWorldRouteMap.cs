using System;
using System.Buffers;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Navigation;

/// <summary>The loaded blocks of a path world for one body, which follow a level from column to column.</summary>
internal sealed unsafe class NavWorldRouteMap(NavNativeHandle view) : NavRouteMap
{
    internal override bool IsSameAs(NavRouteMap other) => ReferenceEquals(this, other);

    internal override NavLevelAnswer OnLevel(NavPath path, int index, Vector2 begin, Vector3 feet)
    {
        NavPathStands stands = Stands(path);
        khaoz_nav_waypoint_stand[] rows = stands.Rows;
        var body = new khaoz_nav_leg_body
        {
            from = index == 0 ? new khaoz_nav_stand { rank = (uint)khaoz_nav_rank.KHAOZ_NAV_NO_RANK } : rows[index - 1].stand,
            begin_x = begin.X,
            begin_z = begin.Y,
            to = rows[index],
            feet = NavNativeQuery.Vector(feet),
        };
        khaoz_nav_world_verdict on;
        int status = khaoz_nav_world_check_levels(view.Token, &body, 1, &on);
        GC.KeepAlive(view);
        NavNativeStatus.ThrowIfFailed(status, "level");
        if (!stands.IsCurrent) return NavLevelAnswer.Unknown;
        return (khaoz_nav_verdict)on.verdict switch
        {
            khaoz_nav_verdict.KHAOZ_NAV_VERDICT_YES => NavLevelAnswer.Yes,
            khaoz_nav_verdict.KHAOZ_NAV_VERDICT_BLOCK => NavLevelAnswer.Unknown,
            _ => NavLevelAnswer.No,
        };
    }

    internal override bool TryRest(NavPath path, Span<Vector3> feet)
    {
        if (feet.IsEmpty) return true;
        NavPathStands stands = Stands(path);
        khaoz_nav_waypoint_stand[] rows = stands.Rows;
        khaoz_nav_rest_point[] points = ArrayPool<khaoz_nav_rest_point>.Shared.Rent(feet.Length);
        khaoz_nav_rest[] rests = ArrayPool<khaoz_nav_rest>.Shared.Rent(feet.Length);
        try
        {
            for (int i = 0; i < feet.Length; i++)
            {
                Vector2 at = path.Waypoints[i].Position;
                points[i] = new() { x = at.X, z = at.Y, stand = rows[i].stand };
            }
            fixed (khaoz_nav_rest_point* asked = points)
            fixed (khaoz_nav_rest* found = rests)
            {
                int status = khaoz_nav_rest_heights(view.Token, asked, (uint)feet.Length, found);
                GC.KeepAlive(view);
                NavNativeStatus.ThrowIfFailed(status, "rest");
            }
            if (!stands.IsCurrent) return false;
            for (int i = 0; i < feet.Length; i++)
            {
                if (rests[i].state != (uint)khaoz_nav_rest_state.KHAOZ_NAV_REST_FOUND) return false;
                feet[i] = new(points[i].x, rests[i].height, points[i].z);
            }
            return true;
        }
        finally
        {
            ArrayPool<khaoz_nav_rest_point>.Shared.Return(points);
            ArrayPool<khaoz_nav_rest>.Shared.Return(rests);
        }
    }

    internal override NavDropTraversal? Drop(NavPath path, int index) => null;

    private static NavPathStands Stands(NavPath path)
        => path.Stands ?? throw new InvalidOperationException("The route was not found on this path world.");
}
