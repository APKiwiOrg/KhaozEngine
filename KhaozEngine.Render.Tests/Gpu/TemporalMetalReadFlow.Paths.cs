using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.Tests.Gpu;

internal sealed partial class TemporalMetalReadFlow
{
    enum Exit { Next, Break, Continue, Return }

    internal readonly record struct ReadCount(int Points, int Gathers, int Other, bool Repeated)
    {
        public static ReadCount operator +(ReadCount left, ReadCount right)
            => new(left.Points + right.Points, left.Gathers + right.Gathers, left.Other + right.Other,
                left.Repeated || right.Repeated);
    }

    readonly record struct Path(ReadCount Reads, Exit Exit = Exit.Next, int ExitAt = -1);
    readonly Dictionary<Scope, ReadCount[]?> _helperPaths = [];

    ReadCount[] Footprints(Scope helper)
    {
        if (_helperPaths.TryGetValue(helper, out var known)) return known ?? throw new UnmodeledStatementException(helper.Start);
        _helperPaths[helper] = null;
        Path[] paths = Walk(helper.Start + 1, helper.End);
        if (paths.Any(path => path.Exit is Exit.Break or Exit.Continue)) throw new UnmodeledStatementException(helper.Start);
        return _helperPaths[helper] = paths.Select(path => path.Reads).Distinct().ToArray();
    }

    Path[] Walk(int start, int end, Scope? slow = null)
    {
        Path[] paths = [default];
        while ((start = SkipSpace(start)) < end)
        {
            var (next, statement) = WalkStatement(start, slow);
            if (next <= start || next > end) throw new UnmodeledStatementException(start);
            paths = Compose(paths, statement);
            start = next;
        }
        return paths;
    }

    static Path[] Compose(Path[] paths, Path[] statement)
        => paths.SelectMany(path => path.Exit != Exit.Next ? [path]
            : statement.Select(step => step with { Reads = path.Reads + step.Reads })).Distinct().ToArray();

    (int Next, Path[] Paths) WalkStatement(int start, Scope? slow)
    {
        if (_source[start] == '{' && _scopes.Find(scope => scope.Start == start) is { } block)
            return (block.End + 1, Walk(block.Start + 1, block.End, slow));
        if (WordAt(start, "switch")) return WalkSwitch(start, slow);
        if (WordAt(start, "if")) return WalkIf(start, slow);
        if (_loops.FirstOrDefault(loop => loop.Start == start) is { End: > 0 } repeating)
            return WalkLoop(repeating);

        var (end, expression, exit) = SimpleStatement(start);
        return (end, ExpressionReads(expression, end - 1).Select(count => new Path(count, exit, exit == Exit.Next ? -1 : start)).ToArray());
    }

    (int Next, Path[] Paths) WalkIf(int start, Scope? slow)
    {
        int condition = SkipSpace(start + 2);
        int body = SkipSpace(ConditionEnd(condition));
        int endOfThen = StatementEnd(body);
        int alternative = SkipSpace(endOfThen);
        bool hasElse = WordAt(alternative, "else");
        int end = hasElse ? StatementEnd(SkipSpace(alternative + 4)) : endOfThen;
        var truth = ConstantTruth(condition, body);

        // Once the slow arm is identified, only its fallthrough belongs to the fast decision.
        Path[] yes = slow?.Start != body ? WalkStatement(body, slow).Paths : [];
        Path[] no = hasElse ? WalkStatement(SkipSpace(alternative + 4), slow).Paths : [default];
        if (truth == false) yes = [];
        if (truth == true) no = [];
        Path[] paths = ExpressionReads(condition, body).SelectMany(reads => yes.Concat(no)
            .Select(path => path with { Reads = reads + path.Reads })).Distinct().ToArray();
        return (end, paths);
    }

    (int Next, Path[] Paths) WalkLoop(Loop loop)
    {
        bool postTest = WordAt(loop.Start, "do");
        bool counted = WordAt(loop.Start, "for");
        int open = SkipSpace(loop.Start + (postTest ? 2 : counted ? 3 : 5));
        int body = postTest ? open : SkipSpace(counted ? ForHeaderEnd(open) : ConditionEnd(open));
        int after = StatementEnd(body);
        int trailingCondition = loop.End;
        if (postTest)
        {
            int tail = SkipSpace(after);
            trailingCondition = SkipSpace(tail + 5);
            if (!WordAt(tail, "while") || SkipSpace(ConditionEnd(trailingCondition)) != loop.End - 1)
                throw new UnmodeledStatementException(tail);
        }
        Path[] paths = WalkStatement(body, slow: null).Paths;
        bool touchesTexture = paths.Any(path => path.Reads != default)
            || ExpressionReads(open, body).Any(reads => reads != default)
            || ExpressionReads(trailingCondition, loop.End).Any(reads => reads != default);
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
