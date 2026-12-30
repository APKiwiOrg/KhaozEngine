using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Navigation;
using Xunit;

namespace KhaozEngine.Tests.Navigation.NativeJudge;

/// <summary>Counts what the managed search answered, because a kind of goal that is never met compares nothing.</summary>
internal sealed class JudgeAnswers
{
    readonly SortedDictionary<string, int> _counts = [];

    internal void Add(string what) => _counts[what] = _counts.GetValueOrDefault(what) + 1;

    internal void Add(string shape, NavPath path)
    {
        // A route without a step only says that the start is a goal cell.
        Add(path.Status == NavPathStatus.Complete && path.Waypoints.Count > 1 ? $"{shape} met" : path.Status.ToString());
    }

    /// <summary>Rare answers get more questions until each kind has been compared.</summary>
    internal bool NeedsMore(int asked, int least, params string[] shapes)
        => asked < least || (asked < 10 * least && !Wanted(shapes).All(_counts.ContainsKey));

    /// <summary>Every kind of goal was met by a walked route, and some question ended partial and some unreachable.</summary>
    internal void RequireAll(params string[] shapes)
        => Assert.All(Wanted(shapes), what => Assert.True(_counts.ContainsKey(what), $"No question ended as '{what}'. {this}"));

    static IEnumerable<string> Wanted(string[] shapes)
        => shapes.Select(shape => $"{shape} met").Append(nameof(NavPathStatus.Partial)).Append(nameof(NavPathStatus.Unreachable));

    public override string ToString() => string.Join(", ", _counts.Select(count => $"{count.Key} {count.Value}"));
}
