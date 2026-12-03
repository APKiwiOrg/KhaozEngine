using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace KhaozEngine.Tests.Gpu;

internal sealed partial class TemporalMetalReadFlow
{
    sealed class Scope(int start, string header, Scope? parent)
    {
        internal int Start { get; } = start;
        internal int End { get; set; }
        internal string Header { get; } = header;
        internal Scope? Parent { get; } = parent;
    }

    readonly record struct Loop(int Start, int End, Scope? Body);

    readonly string _source;
    readonly List<Scope> _scopes = [];
    readonly Dictionary<string, Scope> _helpers = [];
    readonly Loop[] _loops;

    internal TemporalMetalReadFlow(string source)
    {
        _source = Regex.Replace(source, @"//[^\n]*|/\*[\s\S]*?\*/", match =>
            Regex.Replace(match.Value, @"[^\r\n]", " "));
        foreach (Match type in Regex.Matches(_source, @"\bstruct\s+(\w+)"))
            _types.Add(type.Groups[1].Value);
        Scope? scope = null;
        foreach (Match brace in Regex.Matches(_source, "[{}]"))
        {
            if (brace.Value == "{")
            {
                string header = Header(_source, brace.Index);
                scope = new Scope(brace.Index, header, scope);
                _scopes.Add(scope);
                var function = Regex.Match(header, @"^(?:\[\[fragment\]\]\s+)?(?:\w+\s+)+(?<name>\w+)\(");
                if (scope.Parent == null && function.Success)
                    _helpers.Add(function.Groups["name"].Value, scope);
            }
            else if (scope != null)
            {
                scope.End = brace.Index;
                scope = scope.Parent;
            }
        }
        _loops = ReadLoops().ToArray();
    }

    IEnumerable<Loop> ReadLoops()
    {
        var trailingConditions = new HashSet<int>();
        foreach (Match statement in Regex.Matches(_source, @"\b(?:(?:for|while)\s*\(|do\b)"))
        {
            if (trailingConditions.Contains(statement.Index)) continue;
            int at = statement.Index + statement.Length;
            int body = SkipSpace(statement.Value == "do" ? at : MatchingParenthesis(at - 1));
            int end = StatementEnd(body);
            if (statement.Value == "do" && WordAt(SkipSpace(end), "while"))
            {
                int condition = SkipSpace(end);
                trailingConditions.Add(condition);
                end = StatementEnd(SkipSpace(MatchingParenthesis(SkipSpace(condition + 5))));
            }
            yield return new Loop(statement.Index, end, _scopes.Find(scope => scope.Start == body));
        }
    }

    int StatementEnd(int start)
    {
        if (start >= _source.Length) return _source.Length;
        if (_source[start] == '{')
            return (_scopes.Find(scope => scope.Start == start)?.End ?? _source.Length - 1) + 1;
        Match control = Regex.Match(_source[start..], @"^(?:(?<if>if)|switch|for|while)\s*\(");
        if (control.Success)
        {
            int end = StatementEnd(SkipSpace(MatchingParenthesis(start + control.Length - 1)));
            int next = SkipSpace(end);
            return control.Groups["if"].Success && WordAt(next, "else")
                ? StatementEnd(SkipSpace(next + 4)) : end;
        }
        if (WordAt(start, "do"))
        {
            int condition = SkipSpace(StatementEnd(SkipSpace(start + 2)));
            if (!WordAt(condition, "while")) throw new UnmodeledStatementException(condition);
            int semicolon = SkipSpace(ConditionEnd(SkipSpace(condition + 5)));
            if (semicolon >= _source.Length || _source[semicolon] != ';') throw new UnmodeledStatementException(semicolon);
            return semicolon + 1;
        }
        return SimpleStatement(start).End;
    }

    int MatchingParenthesis(int opening)
    {
        int depth = 1;
        for (int i = opening + 1; i < _source.Length; i++)
        {
            if (_source[i] == '(') depth++;
            if (_source[i] == ')' && --depth == 0) return i + 1;
        }
        return _source.Length;
    }

    int SkipSpace(int index)
    {
        while (index < _source.Length && char.IsWhiteSpace(_source[index])) index++;
        return index;
    }

    bool WordAt(int index, string word) => _source.AsSpan(index).StartsWith(word, StringComparison.Ordinal)
        && (index + word.Length == _source.Length || !char.IsLetterOrDigit(_source[index + word.Length])
            && _source[index + word.Length] != '_');

    static string Header(string source, int opening)
    {
        int end = source.AsSpan(0, opening).TrimEnd().Length;
        if (end == 0) return "";
        if (source[end - 1] == ')')
        {
            int nested = 1;
            int parentheses = end - 2;
            for (; parentheses >= 0; parentheses--)
            {
                if (source[parentheses] == ')') nested++;
                if (source[parentheses] == '(' && --nested == 0) break;
            }
            if (parentheses >= 0)
            {
                int keywordEnd = source.AsSpan(0, parentheses).TrimEnd().Length;
                int keywordStart = keywordEnd;
                while (keywordStart > 0 && char.IsLetter(source[keywordStart - 1])) keywordStart--;
                if (source[keywordStart..keywordEnd] is "for" or "while" or "if")
                    return source[keywordStart..end];
            }
        }
        int line = source.LastIndexOf('\n', end - 1);
        return source[(line + 1)..end].Trim();
    }

    internal Match[] Calls(string resource)
        => Regex.Matches(_source, @"(?m)^[ \t]*(?:\w+\s+)?\w+\s*=\s*(?<reader>\w+)\(\s*(?:\(&\w+\)->)?"
                + resource + @"\s*,[^\n]*;")
            .Where(call => _helpers.TryGetValue(call.Groups["reader"].Value, out var helper)
                && Footprints(helper).Any(reads => reads != default)).ToArray();

    internal bool HasFootprint(Match call, int reads, int gathers)
    {
        if (_loops.Any(loop => Covers(loop, call.Index) && (loop.Body == null || !SinglePass(loop.Body))))
            return false;

        var paths = ReadPaths(call);
        return paths.Length > 0 && paths.All(path => path == new ReadCount(reads, gathers, 0, false));
    }

    internal ReadCount[] ReadPaths(Match call) => Footprints(_helpers[call.Groups["reader"].Value]);

    internal bool HasFastFootprint(Match previous, Match depth)
    {
        Scope? decision = Ancestors(At(previous.Index)).FirstOrDefault(SinglePass);
        if (decision == null) return false;
        var alternatives = _scopes.Where(scope => scope.Parent == decision && scope.End < previous.Index
            && EndsWithBreak(scope) && _loops.Any(loop => loop.Start >= scope.Start && loop.End <= scope.End
                && (loop.Body == null || !SinglePass(loop.Body)))).ToArray();
        if (alternatives is not [var slow]) return false;
        Path[] paths = Walk(decision.Start + 1, decision.End, slow);
        return paths.Any(path => ReachedDepth(path, depth.Index))
            && paths.All(path => path.Exit is Exit.Break or Exit.Next
                && path.Reads == new ReadCount(9, ReachedDepth(path, depth.Index) ? 8 : 4, 0, false));
    }

    static bool ReachedDepth(Path path, int depth) => path.Exit == Exit.Next || path.ExitAt >= depth;

    internal bool HasRangeExit(Match current, Match previous, Match depth, Func<string, bool> hasMargin)
    {
        Scope? decision = At(previous.Index);
        if (decision == null || !SinglePass(decision) || At(depth.Index) != decision
            || At(current.Index) != decision || current.Index >= previous.Index)
            return false;

        return _scopes.Any(guard => guard.Parent == decision
            && guard.Start > previous.Index && guard.End < depth.Index && hasMargin(guard.Header)
            && EndsWithBreak(guard));
    }

    bool SinglePass(Scope scope)
        => Regex.IsMatch(scope.Header, @"^for\s*\(\s*;\s*;\s*\)$")
            && EndsWithBreak(scope)
            && !Regex.Matches(Body(scope), @"\bcontinue\s*;").Any(jump => _loops
                .LastOrDefault(loop => Covers(loop, scope.Start + jump.Index)).Body == scope);

    static bool Covers(Loop loop, int at) => loop.Start <= at && at < loop.End;
    bool EndsWithBreak(Scope scope) => Regex.IsMatch(Body(scope), @"[;{}]\s*break\s*;\s*$");

    string Body(Scope scope) => _source[scope.Start..scope.End];

    Scope? At(int index) => _scopes.FindLast(scope => scope.Start <= index && scope.End > index);

    static IEnumerable<Scope> Ancestors(Scope? scope)
    {
        for (; scope != null; scope = scope.Parent)
            yield return scope;
    }
}
