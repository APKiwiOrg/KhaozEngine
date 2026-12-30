using System.Collections.Concurrent;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Navigation;

/// <summary>A published route with the facts of its search.</summary>
internal readonly record struct NavNativeRoute(NavPath Path, double Price, int Expanded, bool Certified, bool Straightened);

/// <summary>The searches that whole questions on one map take turns with.</summary>
internal sealed class NavNativeSearchPool
{
    private readonly ConcurrentBag<NavNativeSearch> _searches = [];

    /// <summary>Runs one question to its end on a search lent for this call.</summary>
    internal NavNativeRoute Ask(NavNativeHandle view, in NavNativeQuery query)
    {
        // Callers can overlap, so each call takes its own search.
        if (!_searches.TryTake(out NavNativeSearch? search)) search = new NavNativeSearch();
        khaoz_nav_answer answer = search.Start(view, query.Question, query.Cells);
        var route = new NavNativeRoute(search.Path(answer), answer.price, (int)answer.expanded_cells,
            answer.certified != 0, answer.straightened != 0);
        _searches.Add(search);
        return route;
    }
}
