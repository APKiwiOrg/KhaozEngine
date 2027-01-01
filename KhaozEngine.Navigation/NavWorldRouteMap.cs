using System;
using System.Buffers;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Navigation;

/// <summary>The loaded blocks of a path world for one body, which follow a level from column to column.</summary>
internal sealed unsafe class NavWorldRouteMap(NavPathWorld world, NavNativeHandle view) : NavRouteMap
{
    internal override bool IsSameAs(NavRouteMap other) => ReferenceEquals(this, other);

    internal override long Revision => world.Revision.Now;

    internal override bool IsStill(long revision) => world.Revision.IsStill(revision);

    internal override NavRouteAnswer OnLevel(NavPath path, int index, Vector2 begin, Vector3 feet)
    {
        NavPathStands stands = Stands(path);
        khaoz_nav_waypoint_stand[] rows = stands.Rows;
        var question = new LevelQuestion(view, new()
        {
            from = index == 0 ? new khaoz_nav_stand { rank = (uint)khaoz_nav_rank.KHAOZ_NAV_NO_RANK } : rows[index - 1].stand,
            begin_x = begin.X,
            begin_z = begin.Y,
            to = rows[index],
            feet = NavNativeQuery.Vector(feet),
            close_missing = stands.ClosesMissing ? (byte)1 : (byte)0,
        });
        if (!stands.TryAsk(ref question)) return NavRouteAnswer.Unknown;
        return question.Verdict switch
        {
            khaoz_nav_verdict.KHAOZ_NAV_VERDICT_YES => NavRouteAnswer.Yes,
            khaoz_nav_verdict.KHAOZ_NAV_VERDICT_BLOCK => NavRouteAnswer.Unknown,
            khaoz_nav_verdict.KHAOZ_NAV_VERDICT_UNSURE => NavRouteAnswer.Unsure,
            _ => NavRouteAnswer.No,
        };
    }

    internal override NavRouteAnswer FindRest(NavPath path, Span<Vector3> feet)
    {
        if (feet.IsEmpty) return NavRouteAnswer.Yes;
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
            var question = new RestQuestion(view, points, rests, feet.Length);
            if (!stands.TryAsk(ref question)) return NavRouteAnswer.Unknown;
            for (int i = 0; i < feet.Length; i++)
            {
                if (rests[i].state != (uint)khaoz_nav_rest_state.KHAOZ_NAV_REST_FOUND) return NavRouteAnswer.No;
                feet[i] = new(points[i].x, rests[i].height, points[i].z);
            }
            return NavRouteAnswer.Yes;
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

    private struct LevelQuestion(NavNativeHandle view, khaoz_nav_leg_body leg) : INavRouteQuestion
    {
        private readonly khaoz_nav_leg_body _leg = leg;

        internal khaoz_nav_verdict Verdict { get; private set; }

        public void Ask()
        {
            khaoz_nav_leg_body body = _leg;
            khaoz_nav_world_verdict on;
            int status = khaoz_nav_world_check_levels(view.Token, &body, 1, &on);
            GC.KeepAlive(view);
            NavNativeStatus.ThrowIfFailed(status, "level");
            Verdict = (khaoz_nav_verdict)on.verdict;
        }
    }

    private readonly struct RestQuestion(NavNativeHandle view, khaoz_nav_rest_point[] points, khaoz_nav_rest[] rests,
        int count) : INavRouteQuestion
    {
        public void Ask()
        {
            fixed (khaoz_nav_rest_point* asked = points)
            fixed (khaoz_nav_rest* found = rests)
            {
                int status = khaoz_nav_rest_heights(view.Token, asked, (uint)count, found);
                GC.KeepAlive(view);
                NavNativeStatus.ThrowIfFailed(status, "rest");
            }
        }
    }
}
