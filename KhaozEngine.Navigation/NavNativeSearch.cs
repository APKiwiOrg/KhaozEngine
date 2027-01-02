using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_nav_state;

namespace KhaozEngine.Navigation;

/// <summary>One native search and its route buffer, held by one caller at a time.</summary>
internal sealed unsafe partial class NavNativeSearch : IDisposable
{
    private readonly NavNativeHandle _search = NavNativeHandle.CreateSearch();
    private khaoz_nav_waypoint[] _waypoints = new khaoz_nav_waypoint[64];
    private NavNativeHandle? _stopped;
    private float _radius;

    /// <summary>Starts the question, spending at most the work limit, or all it needs for a limit of zero.</summary>
    internal khaoz_nav_answer Start(NavNativeHandle view, in NavNativeQuery query, uint workLimit = 0)
    {
        khaoz_nav_question question = query.Question;
        question.view = view.Token;
        question.work_limit = workLimit;
        _radius = question.radius;
        khaoz_nav_answer answer = Ask(question, query.ChosenCells);
        query.ReturnCells();
        _stopped = answer.state == (byte)KHAOZ_NAV_STATE_WORK_LIMIT ? view : null;
        GC.KeepAlive(view);
        return answer;
    }

    /// <summary>Goes on with the question that stopped at its work limit.</summary>
    internal khaoz_nav_answer Resume(uint workLimit)
    {
        khaoz_nav_answer answer = Ask(new khaoz_nav_question { resume = 1, work_limit = workLimit }, default);
        if (answer.state != (byte)KHAOZ_NAV_STATE_WORK_LIMIT) _stopped = null;
        return answer;
    }

    /// <summary>Gives up a stopped question, which would otherwise keep its map alive inside the pool.</summary>
    internal void Settle()
    {
        if (_stopped is not { } view) return;
        EndWorld();
        // Its cell limit of zero ends the new question at once, also where a start without a place names an open cell.
        var nowhere = new khaoz_nav_vector { x = float.NaN, y = float.NaN, z = float.NaN };
        Start(view, new(new khaoz_nav_question { start = nowhere, radius = _radius, goal = { anchor = nowhere } }, []));
    }

    /// <summary>Gives up a stopped question. False when the search cannot, so its owner has to replace it.</summary>
    internal bool TrySettle()
    {
        try
        {
            Settle();
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>The route of a ready answer.</summary>
    internal NavPath Path(in khaoz_nav_answer answer)
        => answer.waypoint_count == 0 && answer.status == (byte)khaoz_nav_status.KHAOZ_NAV_STATUS_UNREACHABLE
            ? NavPath.Unreachable : new NavPath(StatusOf(answer), Waypoints(answer));

    private NavWaypoint[] Waypoints(in khaoz_nav_answer answer)
    {
        var route = new NavWaypoint[answer.waypoint_count];
        for (int i = 0; i < route.Length; i++)
        {
            khaoz_nav_waypoint step = _waypoints[answer.first_waypoint + i];
            route[i] = new NavWaypoint(new Vector2(step.x, step.z), step.layer)
            {
                Kind = (khaoz_nav_waypoint_kind)step.kind switch
                {
                    khaoz_nav_waypoint_kind.KHAOZ_NAV_WAYPOINT_WALK => NavWaypointKind.Walk,
                    khaoz_nav_waypoint_kind.KHAOZ_NAV_WAYPOINT_HOP => NavWaypointKind.Hop,
                    khaoz_nav_waypoint_kind.KHAOZ_NAV_WAYPOINT_DROP => NavWaypointKind.Drop,
                    _ => throw new InvalidOperationException($"Unknown native waypoint kind {step.kind}."),
                },
            };
        }
        return route;
    }

    private static NavPathStatus StatusOf(in khaoz_nav_answer answer) => (khaoz_nav_status)answer.status switch
    {
        khaoz_nav_status.KHAOZ_NAV_STATUS_COMPLETE => NavPathStatus.Complete,
        khaoz_nav_status.KHAOZ_NAV_STATUS_PARTIAL => NavPathStatus.Partial,
        khaoz_nav_status.KHAOZ_NAV_STATUS_UNREACHABLE => NavPathStatus.Unreachable,
        _ => throw new InvalidOperationException($"Unknown native route status {answer.status}."),
    };

    public void Dispose()
    {
        _stopped = null;
        _search.Dispose();
    }

    // One question for each call, because only the last question of a search can be resumed. A route that waits for
    // room is fetched with a larger buffer.
    private khaoz_nav_answer Ask(khaoz_nav_question question, ReadOnlySpan<khaoz_nav_cell> cells)
    {
        question.search = _search.Token;
        ulong spent = 0;
        while (true)
        {
            khaoz_nav_answer answer = Call(&question, cells);
            spent += answer.work_spent;
            answer.work_spent = spent;
            switch ((khaoz_nav_state)answer.state)
            {
                case KHAOZ_NAV_STATE_READY:
                case KHAOZ_NAV_STATE_WORK_LIMIT:
                    return answer;
                case KHAOZ_NAV_STATE_ROUTE_ROOM:
                    _waypoints = new khaoz_nav_waypoint[Math.Max((int)answer.waypoint_count, _waypoints.Length * 2)];
                    question = new khaoz_nav_question { search = _search.Token, resume = 1 };
                    cells = default;
                    break;
                case KHAOZ_NAV_STATE_REFUSED:
                    throw new InvalidOperationException(
                        $"The native search refused the question: {(khaoz_nav_reason)answer.reason}.");
                default:
                    throw new InvalidOperationException($"Unknown native search state {answer.state}.");
            }
        }
    }

    // After an error status of the call no answer counts.
    private khaoz_nav_answer Call(khaoz_nav_question* question, ReadOnlySpan<khaoz_nav_cell> cells)
    {
        khaoz_nav_answer answer = default;
        fixed (khaoz_nav_cell* chosen = cells)
        fixed (khaoz_nav_waypoint* waypoints = _waypoints)
        {
            var batch = new khaoz_nav_batch
            {
                byte_size = (uint)sizeof(khaoz_nav_batch),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                questions = question,
                cells = chosen,
                answers = &answer,
                waypoints = waypoints,
                question_count = 1,
                cell_count = (uint)cells.Length,
                waypoint_capacity = (uint)_waypoints.Length,
            };
            int status = khaoz_nav_find_paths(&batch);
            GC.KeepAlive(_search);
            NavNativeStatus.ThrowIfFailed(status, "path");
        }
        return answer;
    }
}
