using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace KhaozEngine.Tests.Gpu;

internal sealed class TemporalMetalReadFlow
{
    sealed class Scope(int start, string header, Scope? parent)
    {
        internal int Start { get; } = start;
        internal int End { get; set; }
        internal string Header { get; } = header;
        internal Scope? Parent { get; } = parent;
    }

    readonly record struct Loop(int Start, int End, Scope? Body);
    enum Access { Read, Gather, Other }

    readonly string _source;
    readonly List<Scope> _scopes = [];
    readonly Dictionary<string, Scope> _helpers = [];
    readonly Loop[] _loops;

    internal TemporalMetalReadFlow(string source)
    {
        _source = Regex.Replace(source, @"//[^\n]*|/\*[\s\S]*?\*/", match =>
            Regex.Replace(match.Value, @"[^\r\n]", " "));
        Scope? scope = null;
        foreach (Match brace in Regex.Matches(_source, "[{}]"))
        {
            if (brace.Value == "{")
            {
                string header = Header(_source, brace.Index);
                scope = new Scope(brace.Index, header, scope);
                _scopes.Add(scope);
                var function = Regex.Match(header, @"^(?:\w+\s+)+(?<name>\w+)\(");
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
        Match control = Regex.Match(_source[start..], @"^(?:(?<if>if)|for|while)\s*\(");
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
            start = SkipSpace(MatchingParenthesis(SkipSpace(condition + 5)));
        }
        int semicolon = _source.IndexOf(';', start);
        return semicolon < 0 ? _source.Length : semicolon + 1;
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
                && ReadSites(helper.Start, helper.End).Any()).ToArray();

    internal bool HasFootprint(Match call, int reads, int gathers)
    {
        if (_loops.Any(loop => Covers(loop, call.Index) && (loop.Body == null || !SinglePass(loop.Body))))
            return false;

        var helper = _helpers[call.Groups["reader"].Value];
        var sites = ReadSites(helper.Start, helper.End).ToArray();
        return sites.All(site => !site.InLoop)
            && sites.Count(site => site.Access == Access.Read) == reads
            && sites.Count(site => site.Access == Access.Gather) == gathers && sites.Length == reads + gathers;
    }

    internal bool HasFastFootprint(Match previous)
    {
        Scope? decision = Ancestors(At(previous.Index)).FirstOrDefault(SinglePass);
        if (decision == null) return false;
        var alternatives = _scopes.Where(scope => scope.Parent == decision && scope.End < previous.Index
            && EndsWithBreak(scope) && _loops.Any(loop => loop.Start >= scope.Start && loop.End <= scope.End
                && (loop.Body == null || !SinglePass(loop.Body)))).ToArray();
        if (alternatives is not [var slow]) return false;
        var sites = ReadSites(decision.Start, slow.Start, decision)
            .Concat(ReadSites(slow.End + 1, decision.End, decision)).ToArray();
        return sites.All(site => !site.InLoop) && sites.Length == 17
            && sites.Count(site => site.Access == Access.Read) == 9
            && sites.Count(site => site.Access == Access.Gather) == 8;
    }

    IEnumerable<(Access Access, bool InLoop)> ReadSites(int start, int end, Scope? decision = null)
    {
        foreach (Match site in Regex.Matches(_source[start..end],
                     @"\.\s*(?<access>read|gather|sample|gather_compare|sample_compare)\s*\(|\b(?<callee>\w+)\s*\("))
        {
            bool inLoop = _loops.Any(loop => Covers(loop, start + site.Index)
                && (loop.Body == null || loop.Body != decision));
            if (site.Groups["access"].Success)
                yield return (site.Groups["access"].Value switch { "read" => Access.Read, "gather" => Access.Gather, _ => Access.Other }, inLoop);
            else if (_helpers.TryGetValue(site.Groups["callee"].Value, out var callee))
            {
                foreach (var read in ReadSites(callee.Start, callee.End))
                    yield return (read.Access, inLoop || read.InLoop);
            }
        }
    }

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
