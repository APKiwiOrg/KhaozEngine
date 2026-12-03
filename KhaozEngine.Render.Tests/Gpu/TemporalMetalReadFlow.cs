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
        internal bool IsLoop => Regex.IsMatch(Header, @"^(?:for|while)\s*\(|^do$");
    }

    readonly string _source;
    readonly List<Scope> _scopes = [];
    readonly Dictionary<string, Scope> _helpers = [];

    internal TemporalMetalReadFlow(string source)
    {
        _source = source;
        Scope? scope = null;
        foreach (Match token in Regex.Matches(source, @"//[^\n]*|/\*[\s\S]*?\*/|(?<brace>[{}])"))
        {
            Group brace = token.Groups["brace"];
            if (!brace.Success) continue;
            if (brace.Value == "{")
            {
                string header = Header(source, brace.Index);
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
    }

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
                && ReadSites(helper).Any()).ToArray();

    internal bool HasFootprint(Match call, int reads, int gathers)
    {
        if (Ancestors(At(call.Index)).Any(scope => scope.IsLoop && !SinglePass(scope)))
            return false;

        var sites = ReadSites(_helpers[call.Groups["reader"].Value]).ToArray();
        return sites.All(site => !site.InLoop)
            && sites.Count(site => !site.Gather) == reads && sites.Count(site => site.Gather) == gathers;
    }

    IEnumerable<(bool Gather, bool InLoop)> ReadSites(Scope helper)
    {
        foreach (Match site in Regex.Matches(Body(helper), @"\.(?:read|gather)\(|\b(?<callee>\w+)\("))
        {
            bool inLoop = Ancestors(At(helper.Start + site.Index)).Any(scope => scope.IsLoop);
            if (!site.Groups["callee"].Success)
                yield return (site.Value == ".gather(", inLoop);
            else if (_helpers.TryGetValue(site.Groups["callee"].Value, out var callee))
            {
                foreach (var read in ReadSites(callee))
                    yield return (read.Gather, inLoop || read.InLoop);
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
            && !Regex.Matches(Body(scope), @"\bcontinue\s*;").Any(jump =>
                Ancestors(At(scope.Start + jump.Index)).FirstOrDefault(s => s.IsLoop) == scope);

    bool EndsWithBreak(Scope scope) => Regex.IsMatch(Body(scope), @"[;{}]\s*break\s*;\s*$");

    string Body(Scope scope) => _source[scope.Start..scope.End];

    Scope? At(int index) => _scopes.FindLast(scope => scope.Start <= index && scope.End > index);

    static IEnumerable<Scope> Ancestors(Scope? scope)
    {
        for (; scope != null; scope = scope.Parent)
            yield return scope;
    }
}
