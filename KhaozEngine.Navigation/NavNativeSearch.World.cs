using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_nav_state;

namespace KhaozEngine.Navigation;

/// <summary>How far a question on a path world came.</summary>
internal enum NavWorldState : byte
{
    Ready,
    WorkLimit,

    /// <summary>It needs a block that is not loaded, and goes on once that is there.</summary>
    Missing,

    /// <summary>Blocks that it had read were replaced, so the caller asks it anew.</summary>
    Changed,
}

/// <summary>What a question on a path world has so far, with the route once it is ready.</summary>
internal readonly record struct NavWorldAnswer(NavWorldState State, NavNativeRoute Route, NavBlockPlace Missing, int Work);

internal sealed unsafe partial class NavNativeSearch
{
    private khaoz_nav_waypoint_stand[] _stands = [];
    private khaoz_nav_world_question _question;
    private NavNativeQuery _query;

    /// <summary>Starts a question on a path world. It keeps the cells of the query until it ends.</summary>
    internal NavWorldAnswer StartWorld(NavPathWorld world, NavNativeHandle view, in NavNativeQuery query, bool closeMissing,
        uint workLimit)
    {
        EndWorld();
        _query = query;
        _question = new()
        {
            question = query.Question,
            block_limit = world.BlockLimit,
            close_missing = closeMissing ? (byte)1 : (byte)0,
            keep_route = 1,
        };
        _radius = query.Question.radius;
        _stopped = view;
        return RunWorld(world, view, workLimit);
    }

    /// <summary>Goes on with the question that waits here.</summary>
    internal NavWorldAnswer ResumeWorld(NavPathWorld world, uint workLimit)
    {
        _question.question.resume = 1;
        return RunWorld(world, _stopped!, workLimit);
    }

    private NavWorldAnswer RunWorld(NavPathWorld world, NavNativeHandle view, uint workLimit)
    {
        _question.question.work_limit = workLimit;
        if (_stands.Length < _waypoints.Length) _stands = new khaoz_nav_waypoint_stand[_waypoints.Length];
        int spent = 0;
        while (true)
        {
            khaoz_nav_world_answer answer = AskWorld(view, _question, _query.ChosenCells, _waypoints, _stands,
                out NavNativeHandle? hold);
            spent = checked(spent + (int)answer.answer.work_spent);
            switch ((khaoz_nav_state)answer.answer.state)
            {
                case KHAOZ_NAV_STATE_READY:
                    EndWorld();
                    NavPath path = hold is null ? Path(answer.answer) : WorldPath(world, answer.answer, hold);
                    return new(NavWorldState.Ready, new(path, answer.answer.price, (int)answer.answer.expanded_cells,
                        answer.answer.certified != 0, answer.answer.straightened != 0), default, spent);
                case KHAOZ_NAV_STATE_WORK_LIMIT:
                    return new(NavWorldState.WorkLimit, default, default, spent);
                case KHAOZ_NAV_STATE_MISSING_BLOCK:
                    return new(NavWorldState.Missing, default, new(answer.missing.x, answer.missing.z), spent);
                case KHAOZ_NAV_STATE_BLOCK_LIMIT:
                    // It ends without a route, as a cell limit does that came no nearer to the goal.
                    EndWorld();
                    return new(NavWorldState.Ready, new(NavPath.Unreachable, 0d, 0, false, false), default, spent);
                case KHAOZ_NAV_STATE_ROUTE_ROOM:
                    int room = Math.Max((int)answer.answer.waypoint_count, _waypoints.Length * 2);
                    _waypoints = new khaoz_nav_waypoint[room];
                    _stands = new khaoz_nav_waypoint_stand[room];
                    _question.question.resume = 1;
                    break;
                case KHAOZ_NAV_STATE_CHANGED:
                case KHAOZ_NAV_STATE_REFUSED when answer.answer.reason is (uint)khaoz_nav_reason.KHAOZ_NAV_REASON_CELLS or
                    (uint)khaoz_nav_reason.KHAOZ_NAV_REASON_NOTHING_TO_RESUME:
                    EndWorld();
                    return new(NavWorldState.Changed, default, default, spent);
                case KHAOZ_NAV_STATE_REFUSED when answer.answer.reason == (uint)khaoz_nav_reason.KHAOZ_NAV_REASON_SEARCH_BUSY:
                    // The loader looks at the list of this search right now, so whether it still has one is unknown.
                    ReturnCells();
                    return new(NavWorldState.Changed, default, default, spent);
                default:
                    throw new InvalidOperationException(
                        $"The native search refused the question: {(khaoz_nav_reason)answer.answer.reason}.");
            }
        }
    }

    private void EndWorld()
    {
        ReturnCells();
        _stopped = null;
    }

    private void ReturnCells()
    {
        if (_query.Cells is not null) _query.ReturnCells();
        _query = default;
    }

    private NavPath WorldPath(NavPathWorld world, in khaoz_nav_answer answer, NavNativeHandle hold)
    {
        NavWaypoint[] route = Waypoints(answer);
        khaoz_nav_waypoint_stand[] rows = _stands.AsSpan((int)answer.first_waypoint, route.Length).ToArray();
        // Ranks of different columns say nothing about levels, so the layers of the route count its changes of level.
        int level = 0;
        for (int i = 0; i < route.Length; i++)
        {
            if (rows[i].new_level != 0) level++;
            route[i] = route[i] with { Layer = level };
        }
        return new NavPath(StatusOf(answer), route)
        {
            Stands = new(world, rows, hold) { ClosesMissing = _question.close_missing != 0 },
        };
    }

    /// <summary>One native call for a question on a path world.</summary>
    internal khaoz_nav_world_answer AskWorld(NavNativeHandle world, khaoz_nav_world_question request,
        ReadOnlySpan<khaoz_nav_cell> cells, Span<khaoz_nav_waypoint> waypoints,
        Span<khaoz_nav_waypoint_stand> stands, out NavNativeHandle? route)
    {
        if (!stands.IsEmpty && stands.Length < waypoints.Length)
            throw new ArgumentException("The stand buffer needs room for every waypoint.", nameof(stands));

        request.byte_size = (uint)sizeof(khaoz_nav_world_question);
        request.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        request.question.view = world.Token;
        request.question.search = _search.Token;
        request.cell_count = (uint)cells.Length;
        request.waypoint_capacity = (uint)waypoints.Length;
        khaoz_nav_world_answer answer;
        fixed (khaoz_nav_cell* chosen = cells)
        fixed (khaoz_nav_waypoint* routeRows = waypoints)
        fixed (khaoz_nav_waypoint_stand* standRows = stands)
        {
            request.cells = chosen;
            request.waypoints = routeRows;
            request.stands = standRows;
            int status = khaoz_nav_world_path(&request, &answer);
            GC.KeepAlive(world);
            GC.KeepAlive(_search);
            NavNativeStatus.ThrowIfFailed(status, "world path");
        }

        route = NavNativeHandle.OwnRoute(answer.route);
        return answer;
    }
}
