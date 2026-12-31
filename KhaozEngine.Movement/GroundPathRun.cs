using System.Diagnostics.CodeAnalysis;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>One question on a path world from its first call to its route. It waits for blocks, and begins again when
/// blocks that it had read were replaced.</summary>
internal sealed class GroundPathRun(GroundPathMap map, GroundQuestion question, MissingBlocks missing)
{
    // A question that finds the map changed again and again leaves the rest to the next tick.
    private const int MostStarts = 4;

    private bool _started;
    private long _revision;
    private NavBlockPlace? _lacking;

    internal GroundPathMap Map => map;

    internal GroundQuestion Question => question;

    /// <summary>Whether a search holds a part of this question.</summary>
    internal bool Started => _started;

    /// <summary>Whether the question waits for a block that is not loaded.</summary>
    [MemberNotNullWhen(true, nameof(_lacking))]
    internal bool Waits => _lacking is not null;

    /// <summary>Whether the map changed since the question began to wait. If not, it asks for its block again, because
    /// the loader only hears what movers still want.</summary>
    internal bool CanGoOn()
    {
        map.World.RequireLive();
        if (!Waits) return true;
        if (map.World.Revision.Now == _revision)
        {
            map.World.Want(_lacking.Value);
            return false;
        }
        _lacking = null;
        return true;
    }

    /// <summary>Forgets what the search did, which another question now uses.</summary>
    internal void StartOver() => _started = false;

    /// <summary>Spends up to a limit of work, or all it needs for zero. Null means that it is not done.</summary>
    internal NavNativeRoute? Advance(NavNativeSearch search, uint workLimit, ref int spent)
    {
        for (int start = 0; start < MostStarts; start++)
        {
            // Read first, so a change during the call makes the question look again.
            _revision = map.World.Revision.Now;
            NavWorldAnswer answer;
            if (_started)
                answer = search.ResumeWorld(map.World, workLimit);
            else
            {
                var view = map.View;
                NavNativeQuery query = map.Query(question, out NavBlockPlace? absent);
                if (absent is { } place && missing != MissingBlocks.Close)
                {
                    query.ReturnCells();
                    return Lack(place);
                }
                _started = true;
                answer = search.StartWorld(map.World, view, query, missing == MissingBlocks.Close, workLimit);
                // The search takes the newest map, where the ranks of the chosen cells can name other places.
                if (query.NamesCells && !map.World.Revision.IsStill(_revision))
                {
                    answer.Route.Path?.LetGo();
                    answer = answer with { State = NavWorldState.Changed };
                }
            }
            spent = checked(spent + answer.Work);
            switch (answer.State)
            {
                case NavWorldState.Ready:
                    _started = false;
                    return answer.Route;
                case NavWorldState.WorkLimit:
                    return null;
                case NavWorldState.Missing:
                    return Lack(answer.Missing);
                default:
                    _started = false;
                    if (workLimit != 0) return null;
                    break;
            }
        }
        return null;
    }

    private NavNativeRoute? Lack(NavBlockPlace place)
    {
        if (missing == MissingBlocks.Stop) return new(NavPath.NotLoaded, 0d, 0, false, false);
        _lacking = place;
        map.World.Want(place);
        return null;
    }
}
