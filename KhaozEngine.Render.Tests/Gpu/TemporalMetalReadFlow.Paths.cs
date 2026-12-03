using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.Tests.Gpu;

internal sealed partial class TemporalMetalReadFlow
{
    enum Exit { Next, Break, Continue, Return }

    readonly record struct ReadCount(int Points, int Gathers, int Other, bool Repeated)
    {
        public static ReadCount operator +(ReadCount left, ReadCount right)
            => new(left.Points + right.Points, left.Gathers + right.Gathers, left.Other + right.Other,
                left.Repeated || right.Repeated);
    }

    readonly record struct Path(ReadCount Reads, Exit Exit = Exit.Next, int ExitAt = -1);
    readonly Dictionary<Scope, ReadCount[]> _helperPaths = [];

    ReadCount[] Footprints(Scope helper)
    {
        if (_helperPaths.TryGetValue(helper, out var known)) return known;
        _helperPaths[helper] = [new(0, 0, 1, true)];
        return _helperPaths[helper] = Walk(helper.Start + 1, helper.End).Select(path => path.Reads).Distinct().ToArray();
    }

    Path[] Walk(int start, int end, Scope? slow = null)
    {
        Path[] paths = [default];
        while ((start = SkipSpace(start)) < end && paths.Any(path => path.Exit == Exit.Next))
        {
            var (next, statement) = WalkStatement(start, slow);
            paths = paths.SelectMany(path => path.Exit != Exit.Next ? [path]
                : statement.Select(step => step with { Reads = path.Reads + step.Reads })).Distinct().ToArray();
            start = next;
        }
        return paths;
    }

    (int Next, Path[] Paths) WalkStatement(int start, Scope? slow)
    {
        if (_source[start] == '{' && _scopes.Find(scope => scope.Start == start) is { } block)
            return (block.End + 1, Walk(block.Start + 1, block.End, slow));
        if (WordAt(start, "if")) return WalkIf(start, slow);
        if (_loops.FirstOrDefault(loop => loop.Start == start) is { End: > 0 } repeating)
            return WalkLoop(repeating);

        int end = StatementEnd(start);
        Exit exit = WordAt(start, "break") ? Exit.Break : WordAt(start, "continue") ? Exit.Continue
            : WordAt(start, "return") ? Exit.Return : Exit.Next;
        return (end, ExpressionReads(start, end).Select(count => new Path(count, exit, exit == Exit.Next ? -1 : start)).ToArray());
    }

    (int Next, Path[] Paths) WalkIf(int start, Scope? slow)
    {
        int condition = SkipSpace(start + 2);
        int body = SkipSpace(MatchingParenthesis(condition));
        int endOfThen = StatementEnd(body);
        int alternative = SkipSpace(endOfThen);
        bool hasElse = WordAt(alternative, "else");
        int end = hasElse ? StatementEnd(SkipSpace(alternative + 4)) : endOfThen;
        var truth = ConstantTruth(condition, body);

        // Once the slow arm is identified, only its fallthrough belongs to the fast decision.
        Path[] yes = truth != false && slow?.Start != body ? WalkStatement(body, slow).Paths : [];
        Path[] no = truth == true ? [] : hasElse ? WalkStatement(SkipSpace(alternative + 4), slow).Paths : [default];
        Path[] paths = ExpressionReads(condition, body).SelectMany(reads => yes.Concat(no)
            .Select(path => path with { Reads = reads + path.Reads })).Distinct().ToArray();
        return (end, paths);
    }

    (int Next, Path[] Paths) WalkLoop(Loop loop)
    {
        int open = SkipSpace(loop.Start + (WordAt(loop.Start, "do") ? 2 : WordAt(loop.Start, "for") ? 3 : 5));
        int body = _source[open] == '(' ? SkipSpace(MatchingParenthesis(open)) : open;
        int after = StatementEnd(body);
        Path[] paths = WalkStatement(body, slow: null).Paths;
        bool touchesTexture = paths.Any(path => path.Reads != default)
            || ExpressionReads(open, body).Any(reads => reads != default)
            || ExpressionReads(after, loop.End).Any(reads => reads != default);
        var cost = new ReadCount(0, 0, 0, touchesTexture);
        return (loop.End, [new(cost), .. paths.Where(path => path.Exit == Exit.Return)
            .Select(path => path with { Reads = cost })]);
    }

    bool? ConstantTruth(int start, int end)
    {
        ReadOnlySpan<char> expression = _source.AsSpan(start, end - start).Trim();
        while (expression.Length >= 2 && expression[0] == '(' && expression[^1] == ')')
            expression = expression[1..^1].Trim();
        if (expression.SequenceEqual("true")) return true;
        if (expression.SequenceEqual("false")) return false;
        return null;
    }

    static ReadCount[] Add(IEnumerable<ReadCount> first, IEnumerable<ReadCount> second)
        => first.SelectMany(left => second.Select(right => left + right)).Distinct().ToArray();
}
